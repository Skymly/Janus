$ErrorActionPreference = "Stop"
$utf8 = New-Object System.Text.UTF8Encoding $false
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8
function Send-Result([string]$Id, [string]$Result) {
    $line = "{`"jsonrpc`":`"2.0`",`"id`":$Id,`"result`":$Result}"
    [Console]::Out.WriteLine($line)
    [Console]::Out.Flush()
}
while ($null -ne ($line = [Console]::In.ReadLine())) {
    $method = ""
    if ($line -match '"method"\s*:\s*"([^"]+)"') { $method = $Matches[1] }
    $id = "0"
    if ($line -match '"id"\s*:\s*(\d+)') { $id = $Matches[1] }
    switch ($method) {
        "initialize" {
            Send-Result $id "{`"protocolVersion`":`"2024-11-05`",`"capabilities`":{`"tools`":{}},`"serverInfo`":{`"name`":`"fixture`"}}"
        }
        "notifications/initialized" { }
        "tools/list" {
            Send-Result $id "{`"tools`":[{`"name`":`"echo`",`"description`":`"Echo text from stdio fixture.`"}]}"
        }
        "tools/call" {
            $text = ""
            if ($line -match '"text"\s*:\s*"((?:\\.|[^"\\])*)"') { $text = $Matches[1] }
            if ($text -eq "SLEEP") { Start-Sleep -Seconds 30 }
            $escaped = $text.Replace("\","\\").Replace('"','\"')
            Send-Result $id "{`"content`":[{`"type`":`"text`",`"text`":`"stdio:$escaped`"}]}"
        }
    }
}
