$ErrorActionPreference = "Stop"
$pidPath = $args[0]
Set-Content -Path $pidPath -Value $PID -NoNewline
$utf8 = New-Object System.Text.UTF8Encoding $false
[Console]::InputEncoding = $utf8
while ($null -ne [Console]::In.ReadLine()) { }
