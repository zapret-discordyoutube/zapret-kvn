Set-Location C:\Users\privacy\kvn-next\app\winui
dotnet build Spike.csproj -c Release -p:Platform=x64 -nologo -v:m 2>&1 | Out-File C:\Users\privacy\build-full.txt -Encoding utf8
$errs = Select-String -Path C:\Users\privacy\build-full.txt -Pattern "error " | Select-Object -First 12 | ForEach-Object { $_.Line.Substring(0, [Math]::Min(300, $_.Line.Length)) }
if ($errs) { "BUILD FAILED"; $errs } else { "BUILD OK" }
