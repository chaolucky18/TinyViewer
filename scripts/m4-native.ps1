param([string]$Initial, [string]$Selected)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class NativeM4 {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder name,int n);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h,uint m,IntPtr w,string text);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
}
'@
function Wait-ViewerCondition([scriptblock]$Test, [string]$Label) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 60
        if (& $Test) { return }
    } while ($timer.ElapsedMilliseconds -lt 6500)
    throw $Label
}
function Find-ViewerControl([string]$Id) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
}
function Invoke-ViewerButton([string]$Id) {
    $button = Find-ViewerControl $Id
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Test-ViewerPath([string]$Expected) {
    $field = Find-ViewerControl 'PathValue'
    if (!$field) { return $false }
    $value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current
    $value.IsReadOnly -and $value.Value -ceq $Expected
}
$app = Start-Process -FilePath (Resolve-Path '.\TinyPicViewer.exe') -ArgumentList ('"' + $Initial + '"') -PassThru
try {
    Wait-ViewerCondition { $app.Refresh(); $app.MainWindowHandle -ne [IntPtr]::Zero } 'EXE window'
    $window = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    Wait-ViewerCondition { Find-ViewerControl 'InfoButton' } 'InfoButton'
    Invoke-ViewerButton 'InfoButton'
    Wait-ViewerCondition { Test-ViewerPath $Initial } 'Command line path'
    Invoke-ViewerButton 'CloseInfoButton'
    Wait-ViewerCondition { !(Find-ViewerControl 'PathValue') -or (Find-ViewerControl 'PathValue').Current.IsOffscreen } 'Close details'
    Invoke-ViewerButton 'InfoButton'
    Wait-ViewerCondition { Test-ViewerPath $Initial } 'Reopen'
    Invoke-ViewerButton 'OpenButton'
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Window)
    Wait-ViewerCondition { $window.FindFirst([Windows.Automation.TreeScope]::Children,$condition) } 'Open dialog'
    $dialog = $window.FindFirst([Windows.Automation.TreeScope]::Children,$condition)
    Start-Sleep -Milliseconds 500
    $controls = $dialog.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)
    $edit = $controls | Where-Object {
        if ($_.Current.AutomationId -eq '1148') {
            $name = [Text.StringBuilder]::new(100)
            $null = [NativeM4]::GetClassName([IntPtr]$_.Current.NativeWindowHandle,$name,100)
            $name.ToString() -eq 'Edit'
        }
    } | Select-Object -First 1
    $ok = $controls | Where-Object { $_.Current.AutomationId -eq '1' -and $_.Current.NativeWindowHandle } | Select-Object -First 1
    if (!$edit -or [NativeM4]::SendMessage([IntPtr]$edit.Current.NativeWindowHandle,12,[IntPtr]::Zero,$Selected) -eq [IntPtr]::Zero) {
        throw 'Dialog filename'
    }
    $null = [NativeM4]::PostMessage([IntPtr]$dialog.Current.NativeWindowHandle,0x111,[IntPtr]1,[IntPtr]$ok.Current.NativeWindowHandle)
    Wait-ViewerCondition { Test-ViewerPath $Selected } 'Dialog path'
} finally {
    if (!$app.HasExited) {
        $null = $app.CloseMainWindow()
        if (!$app.WaitForExit(2500)) { Stop-Process -Id $app.Id }
    }
    $app.Dispose()
}
