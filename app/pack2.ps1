$ErrorActionPreference='Stop'
$Root='C:\Users\privacy\kvn-ui-spike'; $out="$Root\dist2"; $log="$Root\pack2.log"; $ver='0.9.0'
function L($m){ "$(Get-Date -Format T) $m" | Add-Content $log }
"" | Set-Content $log
try {
  Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$out\stage" | Out-Null
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  Set-Location "$Root\winui"
  L 'publish app'; & dotnet publish -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:PublishReadyToRun=true -nologo -v:m -o "$out\stage\app" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  if(-not (Test-Path "$out\stage\app\ZapretKVN.exe")){ throw 'app publish failed' }
  $before=(Get-ChildItem "$out\stage\app" -Recurse -File | Measure-Object Length -Sum).Sum
  Get-ChildItem "$out\stage\app" -Directory | Where-Object { $_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]+)*$' -and $_.Name -notmatch '^(en|en-US|ru|ru-RU)$' } | Remove-Item -Recurse -Force
  Get-ChildItem "$out\stage\app" -Recurse -Include *.pdb | Remove-Item -Force
  $after=(Get-ChildItem "$out\stage\app" -Recurse -File | Measure-Object Length -Sum).Sum
  L ("app files: {0} MB -> {1} MB after pruning locales" -f [int]($before/1MB), [int]($after/1MB))
  Set-Location "$Root\launcher"
  L 'publish launcher'; & dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:EnableCompressionInSingleFile=true -nologo -v:m -o "$out\launcher" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  Copy-Item "$out\launcher\ZapretKVN.exe" "$out\stage\ZapretKVN.exe"
  L ("launcher: {0:N1} MB" -f ((Get-Item "$out\stage\ZapretKVN.exe").Length/1MB))
  # payload for the installer (no data folder) and the portable zip (with data\)
  & dotnet run --project "$Root\zipdir" -c Release -- "$out\stage" "$out\payload.zip"
  New-Item -ItemType Directory "$out\stage\data" | Out-Null; "Здесь хранятся настройки и статистика портативной версии Zapret KVN." | Set-Content "$out\stage\data\README.txt" -Encoding UTF8
  $portable="$out\ZapretKVN-$ver-portable-win-x64.zip"
  & dotnet run --project "$Root\zipdir" -c Release -- "$out\stage" "$portable"
  L ("portable zip: {0:N1} MB" -f ((Get-Item $portable).Length/1MB))
  Set-Location "$Root\setup"
  L 'publish setup'; & dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true "-p:PayloadZip=$out\payload.zip" -nologo -v:m -o "$out\setup" 2>&1 | Select-Object -Last 2 | ForEach-Object { L $_ }
  Copy-Item "$out\setup\ZapretKVN-Setup.exe" "$out\ZapretKVN-Setup-$ver.exe"
  L ("setup exe: {0:N1} MB" -f ((Get-Item "$out\ZapretKVN-Setup-$ver.exe").Length/1MB))
  Get-ChildItem $out -File | Where-Object { $_.Name -match 'Setup|portable' } | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)" } | Set-Content "$out\SHA256SUMS.txt"
  L 'OK'
} catch { L ("FAILED: " + $_.Exception.Message) }
"PACKDONE" | Add-Content $log
