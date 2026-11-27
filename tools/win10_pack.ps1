# Builds the Dev package on win10: portable zip, installer, launcher. Usage: win10_pack.ps1 -Version 0.9.0-dev1
param([string]$Version = '0.9.0-dev1', [string]$Core = 'C:\Users\privacy\kvn-next-core-min')
$ErrorActionPreference = 'Stop'
$Next = 'C:\Users\privacy\kvn-next'; $Root = "$Next\app"; $out = "$Next\dist"; $log = "$out\pack.log"; $ver = $Version
function L($m) { "$(Get-Date -Format T) $m" | Add-Content $log }
New-Item -ItemType Directory $out -Force | Out-Null; "" | Set-Content $log
try {
  foreach ($d in "$out\stage", "$out\launcher", "$out\setup") { Remove-Item -Recurse -Force $d -ErrorAction SilentlyContinue }
  Remove-Item "$out\*.zip", "$out\*.exe", "$out\SHA256SUMS.txt" -ErrorAction SilentlyContinue
  New-Item -ItemType Directory "$out\stage" | Out-Null
  Set-Location "$Root\winui"
  L 'publish app'; & dotnet publish Spike.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:PublishReadyToRun=true "-p:Version=$($ver -replace '-.*$','')" -nologo -v:m -o "$out\stage\app" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  if (-not (Test-Path "$out\stage\app\ZapretKVN.exe")) { throw 'app publish failed' }
  $before = (Get-ChildItem "$out\stage\app" -Recurse -File | Measure-Object Length -Sum).Sum
  Get-ChildItem "$out\stage\app" -Directory | Where-Object { $_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]+)*$' -and $_.Name -notmatch '^(en|en-US|ru|ru-RU)$' } | Remove-Item -Recurse -Force
  Get-ChildItem "$out\stage\app" -Recurse -Include *.pdb | Remove-Item -Force
  # the native cores (the pinned bundle) go to app\core, with their licenses
  New-Item -ItemType Directory "$out\stage\app\core" | Out-Null
  Copy-Item "$Core\*" "$out\stage\app\core" -Recurse -Exclude cache.db
  Copy-Item "$Next\core-licenses\*" "$out\stage\app\core"
  Copy-Item "$Next\docs\guides\first-steps.md" "$out\stage\GUIDE-ru.md"
  $after = (Get-ChildItem "$out\stage\app" -Recurse -File | Measure-Object Length -Sum).Sum
  L ("app files: {0} MB -> {1} MB after pruning locales and adding cores" -f [int]($before/1MB), [int]($after/1MB))
  Set-Location "$Root\launcher"
  L 'publish launcher'; & dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:EnableCompressionInSingleFile=true "-p:Version=$($ver -replace '-.*$','')" -nologo -v:m -o "$out\launcher" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  Copy-Item "$out\launcher\ZapretKVN.exe" "$out\stage\ZapretKVN.exe"
  L ("launcher: {0:N1} MB" -f ((Get-Item "$out\stage\ZapretKVN.exe").Length / 1MB))
  & dotnet run --project "$Root\zipdir" -c Release -- "$out\stage" "$out\payload.zip"
  New-Item -ItemType Directory "$out\stage\data" | Out-Null; "Здесь хранятся настройки, подписки и журнал портативной версии Zapret KVN." | Set-Content "$out\stage\data\README.txt" -Encoding UTF8
  $portable = "$out\ZapretKVN-$ver-portable-win-x64.zip"
  & dotnet run --project "$Root\zipdir" -c Release -- "$out\stage" $portable
  L ("portable zip: {0:N1} MB" -f ((Get-Item $portable).Length / 1MB))
  Set-Location "$Root\setup"
  L 'publish setup'; & dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true "-p:PayloadZip=$out\payload.zip" "-p:Version=$($ver -replace '-.*$','')" -nologo -v:m -o "$out\setup" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  Copy-Item "$out\setup\ZapretKVN-Setup.exe" "$out\ZapretKVN-Setup-$ver.exe"
  L ("setup exe: {0:N1} MB" -f ((Get-Item "$out\ZapretKVN-Setup-$ver.exe").Length / 1MB))
  Get-ChildItem $out -File | Where-Object { $_.Name -match 'Setup|portable' } | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)" } | Set-Content "$out\SHA256SUMS.txt"
  L 'OK'
} catch { L ("FAILED: " + $_.Exception.Message) }
"PACKDONE" | Add-Content $log
