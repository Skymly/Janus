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
            if ($env:JANUS_TEST_RPC -eq "unsupported") { Send-Result $id '{"protocolVersion":"2099-12-31"}'; continue }
            Send-Result $id "{`"protocolVersion`":`"2024-11-05`",`"capabilities`":{`"tools`":{}},`"serverInfo`":{`"name`":`"fixture`"}}"
        }
        "notifications/initialized" { }
        "tools/list" {
            if ($env:JANUS_TEST_RPC -eq 'pages') {
                if ($line.Contains('"cursor":"next"')) {
                    Send-Result $id '{"tools":[{"name":"second"}]}'
                } else {
                    [Console]::Out.WriteLine('{"jsonrpc":"2.0","id":' + $id + ',"method":"ping"}')
                    [Console]::Out.Flush()
                    $reply = [Console]::In.ReadLine() | ConvertFrom-Json
                    if ($reply.id -ne $id -or $null -eq $reply.result) { exit 1 }
                    Send-Result $id '{"tools":[{"name":"first"}],"nextCursor":"next"}'
                }
                continue
            }
            Send-Result $id "{`"tools`":[{`"name`":`"echo`",`"description`":`"Echo text from stdio fixture.`"}]}"
        }
        "tools/call" {
            $text = ""
            if ($line -match '"text"\s*:\s*"((?:\\.|[^"\\])*)"') { $text = $Matches[1] }
            if ($text -eq "SLEEP") { [IO.File]::WriteAllText($env:JANUS_SLEEP_SIGNAL,"entered"); Start-Sleep -Seconds 30 }
            $escaped = $text.Replace("\","\\").Replace('"','\"')
            Send-Result $id "{`"content`":[{`"type`":`"text`",`"text`":`"stdio:$escaped`"}]}"
        }
    }
}
