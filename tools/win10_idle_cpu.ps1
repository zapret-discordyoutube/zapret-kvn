# CPU of the idle app (elevated: tools/win10_admin_ps1.sh): the packaged build of $Ver runs from a clean portable root; CPU seconds are read from the process over 40 s with the window shown, then 40 s with it hidden to the tray.
param([string]$Ver = '0.9.0-dev8')
$out = "C:\Users\privacy\kvn-idle-cpu-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$base = "C:\Users\privacy\kvn-idle-cpu"; $rel = "C:\Users\privacy\kvn-releases"
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
try {
  Expand-Archive "$rel\$Ver\ZapretKVN-$Ver-portable-win-x64.zip" "$base\root" -Force
  Remove-Item -Recurse -Force "$base\root\data" -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$base\root\data" | Out-Null
  $env:KVN_DATA = "$base\root\data"; Start-Process "$base\root\ZapretKVN.exe"; Start-Sleep 25
  $p = Get-Process ZapretKVN | Where-Object { $_.Path -like "$base*" } | Select-Object -First 1
  L "running: $([bool]$p); ws $([int]($p.WorkingSet64/1MB)) MB; threads $($p.Threads.Count)"
  function Cpu($sec) { $a = (Get-Process -Id $p.Id).TotalProcessorTime.TotalSeconds; Start-Sleep $sec; $b = (Get-Process -Id $p.Id).TotalProcessorTime.TotalSeconds; [math]::Round(($b - $a) / $sec * 100 / [Environment]::ProcessorCount, 2) }
  L "idle, window shown (dashboard, not connected): $(Cpu 40) % of the machine"
  Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class W { [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c); }'
  $p.Refresh(); [W]::ShowWindow($p.MainWindowHandle, 0) | Out-Null; Start-Sleep 3
  L "window hidden: $(Cpu 40) % of the machine"
} catch { L ("FAILED: " + $_.Exception.Message) }
Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
L "IDLEDONE"
