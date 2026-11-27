Set-Location C:\Users\privacy\kvn-next\app\winui
dotnet build Spike.csproj -c Release -p:Platform=x64 -nologo -v:q 2>&1 | Select-String -Pattern "error|Warn|Error|Ошиб|Предупр" | Select-Object -First 40 | ForEach-Object { $_.Line.Substring(0, [Math]::Min(300, $_.Line.Length)) }
"BUILDDONE"
