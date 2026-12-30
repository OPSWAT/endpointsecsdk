# Clicks through the tool's window using Windows UI Automation (built into Windows) and checks
# each press on the screen and in the tool's own request log. Takes about 80 seconds.
#   powershell -STA -ExecutionPolicy Bypass -File tests\ui_test.ps1 [-Exe <path>] [-Shots <folder>]
# It must run in a signed-in desktop session. It only sends read-only requests, and it does not
# press Update SDK, Logs or Documentation. The exit code is the number of failed checks.
param([string]$Exe = "$PSScriptRoot\..\target\release\oesis-assessment-tool.exe", [string]$Shots = "$env:TEMP\oesis-ui-test")
[void](New-Item -ItemType Directory -Force $Shots)
$Exe = (Resolve-Path $Exe).Path
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class Win { 
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
 [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint c, uint t);
 [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }
"@
[void][Win]::SetProcessDPIAware()
$A = [System.Windows.Automation.AutomationElement]
$clock = [Diagnostics.Stopwatch]::StartNew()
$script:pass = 0; $script:fail = 0
function Test-That($name, $ok, $detail = '') { if ($ok) { $script:pass++; $m='PASS' } else { $script:fail++; $m='FAIL' }; "{0,4}s {1} {2} {3}" -f [int]$clock.Elapsed.TotalSeconds, $m, $name, $(if ($detail) { "[$detail]" }) }
$cache = New-Object System.Windows.Automation.CacheRequest
foreach ($x in $A::ControlTypeProperty,$A::NameProperty,$A::IsEnabledProperty) { $cache.Add($x) }
function Get-Controls { $scope=$cache.Activate(); try { $all=$script:w.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) } finally { $scope.Dispose() }
  foreach ($e in $all) { $c=$e.Cached; [pscustomobject]@{ E=$e; Type=($c.ControlType.ProgrammaticName -replace 'ControlType.',''); Name=$c.Name; On=$c.IsEnabled; R=$(try { $e.Current.BoundingRectangle } catch { [System.Windows.Rect]::Empty }) } } }
# The tool's own request log: one "=== date time  method  code N" line for each call sent to the SDK.
function Get-Calls { $f = Get-ChildItem "$env:LOCALAPPDATA\OPSWAT\oesis-assessment-tool\logs\requests-*.log" | Where-Object LastWriteTime -ge $began | Sort-Object LastWriteTime | Select-Object -Last 1; if ($f) { @(Select-String -Path $f.FullName -Pattern '^=== ' | ForEach-Object { $_.Line -replace '^=== \S+ \S+\s+','' }) } else { @() } }
function Find-Control($type, $like) { Get-Controls | Where-Object { $_.Type -eq $type -and $_.Name -like $like } }
function Press($c) { $o = $null
  if ($c.E.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$o)) { $o.Invoke() }
  elseif ($c.E.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$o)) { $o.Toggle() }
  elseif ($c.E.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$o)) { $o.Select() }
  else { throw "cannot press $($c.Type) '$($c.Name)'" }
  Start-Sleep -Milliseconds 500 }
function Wait-For([scriptblock]$what, $seconds = 10) { $t=[Diagnostics.Stopwatch]::StartNew(); while ($t.Elapsed.TotalSeconds -lt $seconds) { $r = & $what; if ($r) { return $r }; Start-Sleep -Milliseconds 300 }; $null }
function Edit-Text($i) { $e = @(Get-Controls | Where-Object Type -eq 'Edit' | Sort-Object { $_.R.Top }, { $_.R.Left }); $e[$i].E.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Send-Text($i, $text) { $e = @(Get-Controls | Where-Object Type -eq 'Edit' | Sort-Object { $_.R.Top }, { $_.R.Left }); $e[$i].E.SetFocus(); Start-Sleep -Milliseconds 400; foreach ($ch in $text.ToUpper().ToCharArray()) { $scan = [int64][Win]::MapVirtualKey([uint32][char]$ch, 0) -shl 16; [void][Win]::PostMessage($script:hwnd, 0x100, [IntPtr][int]$ch, [IntPtr]($scan -bor 1)); Start-Sleep -Milliseconds 60; [void][Win]::PostMessage($script:hwnd, 0x101, [IntPtr][int]$ch, [IntPtr]($scan -bor 0xC0000001L)); Start-Sleep -Milliseconds 60 }; Start-Sleep -Milliseconds 700 }
function Save-Shot($name) { $r=$script:w.Current.BoundingRectangle; $b=New-Object Drawing.Bitmap ([int]$r.Width),([int]$r.Height); $g=[Drawing.Graphics]::FromImage($b); $dc=$g.GetHdc(); [void][Win]::PrintWindow($script:hwnd,$dc,2); $g.ReleaseHdc($dc); $b.Save("$Shots\$name.png"); $g.Dispose(); $b.Dispose() }
# The copies this test started: the one below and any copy it starts in turn.
function Get-Tool { @(Get-CimInstance Win32_Process -Filter "Name='oesis-assessment-tool.exe'" | Where-Object { $_.ProcessId -eq $started -or $_.ParentProcessId -eq $started } | ForEach-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }) }
$began = Get-Date
$p = Start-Process $Exe -ArgumentList '--no-elevate','gui','--log','on' -PassThru
$started = $p.Id
try {
  # Where OpenGL is too old the tool starts itself again, so the window may belong to that copy.
  $script:w = Wait-For { foreach ($q in Get-Tool) { $cond = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $q.Id)
    $A::RootElement.FindAll('Children', $cond) | Where-Object { $_.Current.Name -like 'OESIS*' -and $_.Current.BoundingRectangle.Width -gt 400 } | Select-Object -First 1 } } 30
  if ($w) { $p = Get-Process -Id $w.Current.ProcessId }
  Test-That 'window opens' ([bool]$w); if (-not $w) { throw 'no window' }
  $script:hwnd = [IntPtr]$w.Current.NativeWindowHandle; $k = [Win]::GetDpiForWindow($script:hwnd) / 96
  if (-not (Wait-For { Find-Control Button '*Run request' })) { throw 'the console did not appear' }
  # --- while the scan runs
  Test-That 'Rescan is off during a scan' ([bool](Wait-For { -not (Find-Control Button '*Rescan*').On } 8))
  $methods = @(Get-Controls | Where-Object { [Math]::Abs($_.R.Width - 250*$k) -lt 3 -and [Math]::Abs($_.R.Height - 27*$k) -lt 3 })
  Test-That 'method list has names for automation and screen readers' (@($methods | Where-Object Name).Count -gt 0) "$($methods.Count) methods"
  if ($methods.Count -lt 15) { throw "only $($methods.Count) methods found" }
  $before = Edit-Text 1; Press ($methods | Where-Object Name -eq 'GetVersion')
  $isVersion = [bool](Find-Control Text 'GetVersion')
  Test-That 'pressing a method changes the console' ($isVersion -and (Edit-Text 1) -ne $before) ((Edit-Text 1) -replace '\s+',' ')
  Press (Find-Control Button '*Example inputs*'); $n=@(Find-Control Button 'GetOSInfo   *').Count; Test-That 'Example inputs lists the methods' ($n -eq 1); Save-Shot 'ui-examples'
  Press (Find-Control Button '*Example inputs*')
  $more = Get-Controls | Where-Object { $_.Type -eq 'Button' -and [Math]::Abs($_.R.Width - 36*$k) -lt 3 } | Select-Object -First 1
  Press $more; $menu = @(Get-Controls | Where-Object { $_.Type -eq 'Button' -and $_.Name -match 'Device|License|Call log|modules' })
  Test-That 'the ... menu opens' ($menu.Count -ge 3) (($menu.Name) -join ', ')
  $item = $menu | Where-Object Name -match 'Call log' | Select-Object -First 1
  if ($item) { Press $item; $homeLink = Get-Controls | Where-Object { $_.Name -like '*Home*' } | Select-Object -First 1; Test-That 'Call log opens' ([bool]$homeLink); if ($homeLink) { Press $homeLink }; Test-That 'Home returns to the console' ([bool](Find-Control Button '*Run request')) } else { '      SKIP Call log (the menu closed; is someone using the computer?)' }
  # --- after the scan
  $done = Wait-For { Find-Control Text 'Scan complete' } 75
  Test-That 'scan completes' ([bool]$done)
  Test-That 'Rescan is on after the scan' (Find-Control Button '*Rescan*').On
  $combos = @(Get-Controls | Where-Object Type -eq 'ComboBox' | Sort-Object { $_.R.Left })
  $old = @(Get-Controls | Where-Object Type -eq 'Button').Count
  Press $combos[0]
  $rows = @(Wait-For { $r = @(Get-Controls | Where-Object { $_.Type -eq 'Button' -and $_.R.Left -ge ($combos[0].R.Left - 5) -and $_.Name -match '\(\d+\)' }); if ($r.Count -gt 3) { $r } }); Save-Shot 'ui-products'
  Test-That 'product list opens' ($rows.Count -ge 4) "$($rows.Count) products"
  if ($rows.Count -gt 3) {
    $sig = [regex]::Match($rows[3].Name,'\((\d+)\)').Groups[1].Value; Press $rows[3]
    Test-That 'choosing a product updates JSON-In' ((Edit-Text 1) -match "\b$sig\b") $rows[3].Name
    if ($isVersion) {
      $sent = @(Get-Calls).Count
      Press (Find-Control Button '*Run request'); $out = Wait-For { $t = Edit-Text 2; if ($t.Trim().Length -gt 5) { $t } } 15
      Test-That 'Run request gives a reply' ([bool]$out) (("$out" -replace '\s+',' ').Substring(0,[Math]::Min(90,("$out" -replace '\s+',' ').Length)))
      $new = @(Get-Calls | Select-Object -Skip $sent); Test-That 'log: Run sent exactly one GetVersion' (@($new -match '^GetVersion').Count -eq 1 -and $new.Count -eq 1) ($new -join ' | ')
      $clip = [Windows.Forms.Clipboard]::GetDataObject()
      if ([Windows.Forms.Clipboard]::ContainsText() -or @($clip.GetFormats()).Count -eq 0) {
        $kept = [Windows.Forms.Clipboard]::GetText()
        $copies = @(Find-Control Button 'Copy' | Sort-Object { $_.R.Left })
        Press $copies[1]; $got = [Windows.Forms.Clipboard]::GetText()
        Test-That 'Copy puts JSON-Out on the clipboard' (($got -replace '\s','') -eq ((Edit-Text 2) -replace '\s',''))
        Test-That 'Copy shows it worked' ([bool](Get-Controls | Where-Object Name -match 'Copied'))
        if ($kept) { [Windows.Forms.Clipboard]::SetText($kept) } else { [Windows.Forms.Clipboard]::Clear() }
      } else { '      SKIP Copy (clipboard holds something other than text)' }
      Press (Find-Control Button 'Clear'); Test-That 'Clear empties JSON-Out' ((Edit-Text 2).Trim() -eq '')
    }
  }
  $names = @(Get-Controls | ForEach-Object Name); Test-That 'Patch management and Vulnerability are separate, WADriver is gone' (($names -like 'Patch management*') -and ($names -like 'Vulnerability*') -and -not ($names -like 'WADriver*'))
  # Read-only calls that need a library or data file of their own (Update SDK fetches them).
  function Run-Method($module, $method) {
    Press (Get-Controls | Where-Object Name -like "$module*" | Select-Object -First 1)
    Press (Wait-For { Get-Controls | Where-Object { $_.Name -eq $method -and [Math]::Abs($_.R.Width - 250*$k) -lt 3 } | Select-Object -First 1 })
    $sent = @(Get-Calls).Count; Press (Find-Control Button '*Run request')
    Wait-For { $c = @(Get-Calls | Select-Object -Skip $sent); if ($c -match "^$method ") { ,$c } } 60
  }
  $c = Run-Method 'Network scan' 'NetscanGetInterfaceConfiguration'; Test-That 'Network scan lists the interfaces' ("$c" -match 'NetscanGetInterfaceConfiguration \(97770\)\s+code 0 ') ($c -join ' | ')
  # The example scans this computer only. It asks first, so Run it is pressed as well.
  Press (Get-Controls | Where-Object { $_.Name -eq 'NetscanPerformActiveScan' -and [Math]::Abs($_.R.Width - 250*$k) -lt 3 } | Select-Object -First 1); Start-Sleep -Milliseconds 600
  $sent = @(Get-Calls).Count; Press (Find-Control Button '*Run request'); Press (Wait-For { Find-Control Button 'Run it' })
  $c = Wait-For { $c = @(Get-Calls | Select-Object -Skip $sent); if ($c -match '^NetscanPerformActiveScan ') { ,$c } } 30
  Test-That 'the active scan example works as given' ("$c" -match 'NetscanPerformActiveScan \(97771\)\s+code 0 ') ($c -join ' | ')
  $c = Run-Method 'Patch management' 'DetectDriverFirmwarePatches'
  # -1066 and -1067: the driver catalogue does not cover this make or model.
  Test-That 'driver patch detection loads its data and answers' ("$c" -match 'LoadDriverFirmwareDatabase.*code 0 ' -and "$c" -match 'Patches \(50902\)\s+code (0|-1066|-1067) ') ($c -join ' | ')
  # Nothing below is run: these methods change settings.
  function Open-Method($module, $method) {
    $group = Get-Controls | Where-Object Name -like "$module*" | Select-Object -First 1; if (-not $group) { throw "no group '$module' on the left" }
    Press $group
    $row = Wait-For { Get-Controls | Where-Object { $_.Name -eq $method -and [Math]::Abs($_.R.Width - 250*$k) -lt 3 } | Select-Object -First 1 }
    if (-not $row) { throw "no '$method' under '$module' ($($group.Name)); shown: $((Get-Controls | Where-Object { [Math]::Abs($_.R.Width - 250*$k) -lt 3 }).Name -join ', ')" }
    Press $row
    Start-Sleep -Milliseconds 800
  }
  Open-Method 'Compliance' 'SetFirewallState'
  Test-That 'a product of the wrong category is warned about' ([bool](Wait-For { Get-Controls | Where-Object Name -like '*SetFirewallState will not work: it needs a supported product in the Firewall category*' } 5))
  # The product list stays open after an automated choice; press it again to close it.
  if (@(Get-Controls | Where-Object Name -match '\(\d+\)   ').Count -gt 3) { Press (Get-Controls | Where-Object { $_.Type -eq 'ComboBox' } | Sort-Object { $_.R.Left } | Select-Object -First 1); Start-Sleep -Milliseconds 500 }
  Save-Shot 'category'
  Open-Method 'Vulnerability' 'GetProductVulnerabilities'
  Test-That 'a deprecated method is not listed' (-not (Get-Controls | Where-Object Name -eq 'GetSystemVulnerabilities'))
  Test-That 'there is no warning about modules' (-not (Get-Controls | Where-Object Name -match 'modules? not available|partly set up'))
  $link = Get-Controls | Where-Object Name -like 'Files needed: *' | Select-Object -First 1; Test-That 'the console totals the files needed' ($link.Name -match 'Files needed: \d+ files, [\d.]+ MB$') $link.Name
  Press $link; $shown = Wait-For { Get-Controls | Where-Object Name -like 'Patch management: * files, *' }; Test-That 'Files needed lists every group' ([bool]$shown) $shown.Name; Save-Shot 'files'
  Press $shown; Start-Sleep -Milliseconds 600; Save-Shot 'files-open'; Test-That 'a group lists its functions' ([bool](Get-Controls | Where-Object Name -eq 'patch.dat'))
  Press (Get-Controls | Where-Object { $_.Name -like 'Close*' -and $_.Type -eq 'Button' -and $_.R.Top -gt $script:w.Current.BoundingRectangle.Top + 40*$k } | Select-Object -First 1); Start-Sleep -Milliseconds 500
  Open-Method 'Device info' 'CollectDeviceInventory'
  Test-That 'CollectDeviceInventory is under Device info' ((Edit-Text 1) -match '"method":\s*50901')
  # Only checkable with an SDK folder that lacks driv.dat.
  if ($env:OESIS_SDK_DIR -and -not (Test-Path "$env:OESIS_SDK_DIR\driv.dat")) {
    Open-Method 'Vulnerability' 'GetDriverFirmwareVulnerabilities'
    Test-That 'a missing data file is named' ([bool](Wait-For { Get-Controls | Where-Object Name -like '*needs driv.dat, which is not in the SDK folder*' } 5)); Save-Shot 'missing'
  }
  Open-Method 'Device info' 'SetLocationServiceState'; $t = Edit-Text 1
  Test-That 'the location example holds an allowed value' ($t -match '"operation":\s*"enable"') $t
  Open-Method 'Device info' 'SetPowerOptions'; $t = Edit-Text 1
  Test-That 'the power example has something to set' ($t -match '"sleep_timeout":\s*\d+') $t
  # A method that names its own inputs must still be sent for the chosen product.
  Press (Get-Controls | Where-Object Name -like 'Patch management*' | Select-Object -First 1)
  Press (Wait-For { Get-Controls | Where-Object { $_.Name -eq 'GetLatestInstaller' -and [Math]::Abs($_.R.Width - 250*$k) -lt 3 } | Select-Object -First 1 })
  Test-That 'GetLatestInstaller is sent for the product' ((Edit-Text 1) -match ('"signature": ' + $sig + '\b')) ((Edit-Text 1) -replace '\s+',' ')
  $sent = @(Get-Calls).Count; Press (Find-Control Button '*Run request')
  $call = Wait-For { @(Get-Calls | Select-Object -Skip $sent) -match '^GetLatestInstaller' } 30
  Test-That 'log: GetLatestInstaller runs without asking and is not refused' ($call -and "$call" -notmatch 'code -20 ') "$call"
  $combos = @(Get-Controls | Where-Object Type -eq 'ComboBox' | Sort-Object { $_.R.Left })
  Press $combos[1]; $cats = @(Wait-For { $found = @(Get-Controls | Where-Object { $_.Type -eq 'Button' -and $_.R.Left -ge ($combos[1].R.Left - 5) -and $_.R.Right -le ($combos[1].R.Right + 30) -and $_.R.Top -gt $combos[1].R.Bottom }); if ($found.Count -ge 4) { $found } } 5); Save-Shot 'ui-categories'
  Test-That 'category list opens' ($cats.Count -ge 4) (($cats.Name | Select-Object -First 6) -join ', ')
  $first = $cats | Where-Object Name -match 'Browser' | Select-Object -First 1
  if ($first) { Press $first; Press @(Get-Controls | Where-Object Type -eq 'ComboBox' | Sort-Object { $_.R.Left })[0]; $some=@(Get-Controls | Where-Object { $_.Type -eq 'Button' -and $_.R.Left -ge ($combos[0].R.Left - 5) -and $_.Name -match '\(\d+\)' }); Test-That 'category narrows the product list' ($some.Count -gt 0 -and $some.Count -lt $rows.Count) "$($some.Count) of $($rows.Count)"; Save-Shot 'ui-browsers'; if ($some) { Press $some[0] } }
  Send-Text 0 'zzzz'; [void](Wait-For { (Edit-Text 0) -eq 'zzzz' } 4); Test-That 'typing in search works' ((Edit-Text 0) -eq 'zzzz') (Edit-Text 0)
  Test-That 'Run is off when nothing matches' (-not (Find-Control Button '*Run request').On); Save-Shot 'ui-search'
  $sent = @(Get-Calls).Count; Press (Find-Control Button '*Run request'); Start-Sleep 1
  Test-That 'log: pressing Run while off sends nothing' (@(Get-Calls).Count -eq $sent)
  $r = Find-Control Button '*Rescan*'; Press $r
  Test-That 'Rescan starts a scan' ([bool](Wait-For { -not (Find-Control Button '*Rescan*').On } 5))
  $n = Wait-For { $d=@(Get-Calls | Select-Object -Skip $sent) -match '^DetectProducts'; if ($d) { @($d).Count } } 40
  Test-That 'log: Rescan sent one DetectProducts' ($n -eq 1) "$n"
  Test-That 'tool still running at the end' (-not $p.HasExited)
} catch { "ERROR line $($_.InvocationInfo.ScriptLineNumber): $_"; $script:fail++ }
finally { 'Calls in the request log:'; Get-Calls | ForEach-Object { "   $_" }; Get-Tool | Stop-Process -Force; "{0} passed, {1} failed, {2:n0} s" -f $script:pass, $script:fail, $clock.Elapsed.TotalSeconds }
exit $script:fail
