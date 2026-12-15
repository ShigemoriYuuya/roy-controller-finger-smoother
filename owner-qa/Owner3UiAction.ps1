param([int]$TargetPid,[ValidateSet('Open','Enable','Off')][string]$Action)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root=[Windows.Automation.AutomationElement]::RootElement
$cond=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$TargetPid)
$id= @{'Open'='OpenAssist';'Enable'='Enable_LeftRing';'Off'='AllOff'}[$Action]
$elemCond=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
$end=[DateTime]::UtcNow.AddSeconds(4)
do {
 foreach($w in $root.FindAll([Windows.Automation.TreeScope]::Children,$cond)){
  if($w.Current.ProcessId -ne $TargetPid){continue}
  $elem=$w.FindFirst([Windows.Automation.TreeScope]::Descendants,$elemCond)
  if(!$elem -or !$elem.Current.IsEnabled){continue}
  if($Action -eq 'Enable'){
    $pattern=$elem.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if($pattern.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off){throw 'Not initially OFF'}
    $pattern.Toggle()
  } else { $elem.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
  "Invoked $Action ($id)"
  exit 0
 }
 Start-Sleep -Milliseconds 60
} while([DateTime]::UtcNow -lt $end)
throw "Isolated app control unavailable $id"
