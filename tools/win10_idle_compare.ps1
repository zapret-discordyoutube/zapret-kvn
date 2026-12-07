# Idle cost before/after (elevated, session 1: tools/win10_admin_ps1.sh): each version runs from a clean portable root, not connected; CPU (% of ONE core) and
# private memory are read over 90 s with the window shown, then 90 s hidden to the tray. ASCII only (PowerShell 5 reads a BOM-less script as ANSI).
param([string]$Versions = '0.9.29,0.9.32')
$out = "C:\Users\privacy\kvn-idle-compare-log.txt"; "" | Set-Content $out
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $out }
$rel = "C:\Users\privacy\kvn-releases"
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class W { [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c); }'
foreach ($Ver in $Versions.Split(',')) {
  $base = "C:\Users\privacy\kvn-idle-$Ver"
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
  Remove-Item -Recurse -Force $base -ErrorAction SilentlyContinue; New-Item -ItemType Directory $base | Out-Null
  try {
    Expand-Archive "$rel\$Ver\ZapretKVN-$Ver-portable-win-x64.zip" "$base\root" -Force
    Remove-Item -Recurse -Force "$base\root\data" -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$base\root\data" | Out-Null
    $env:KVN_DATA = "$base\root\data"; Start-Process "$base\root\ZapretKVN.exe"; Start-Sleep 30
    $p = Get-Process ZapretKVN | Where-Object { $_.Path -like "$base*" } | Select-Object -First 1
    function Cpu($sec) { $p.Refresh(); $a = $p.TotalProcessorTime.TotalSeconds; Start-Sleep $sec; $p.Refresh(); $b = $p.TotalProcessorTime.TotalSeconds; "{0:N2} % of one core, private {1} MB" -f (($b - $a) / $sec * 100), [int]($p.PrivateMemorySize64/1MB) }
    L "$Ver window shown (not connected): $(Cpu 90)"
    $p.Refresh(); [W]::ShowWindow($p.MainWindowHandle, 0) | Out-Null; Start-Sleep 5
    L "$Ver window hidden: $(Cpu 90)"
  } catch { L ("$Ver FAILED: " + $_.Exception.Message) }
  Get-Process ZapretKVN -ErrorAction SilentlyContinue | Stop-Process -Force
}
L "IDLEDONE"
