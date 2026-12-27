param([switch]$InvalidList, [string]$PidFile)
$ErrorActionPreference = "Stop"
$utf8 = New-Object System.Text.UTF8Encoding $false
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8
if ($PidFile) { [System.IO.File]::WriteAllText($PidFile, [string]$PID) }
$schema = '{"type":"object","properties":{"payload":{"type":"object","properties":{"items":{"type":"array","items":{"$ref":"#/$defs/item"}},"extra":{"type":"object"},"credentials":{"type":"object"}},"required":["items"],"additionalProperties":false},"flag":{"type":"boolean"},"note":{"type":["string","null"]}},"required":["payload","flag"],"additionalProperties":false,"$defs":{"item":{"type":"integer"}}}'
function Send-Message($message) {
    [Console]::Out.WriteLine((ConvertTo-Json -InputObject $message -Depth 40 -Compress))
    [Console]::Out.Flush()
}
$phase = 0
while ($null -ne ($line = [Console]::In.ReadLine())) {
    $request = ConvertFrom-Json -InputObject $line
    if ($phase -eq 0) {
        if ($request.method -ne 'initialize' -or $request.params.protocolVersion -ne '2024-11-05' -or $null -eq $request.id) { throw 'Expected initialize' }
        $phase = 1
    } elseif ($phase -eq 1) {
        if ($request.method -ne 'notifications/initialized' -or $null -ne $request.id) { throw 'Expected initialized notification' }
        $phase = 2
        continue
    } elseif ($request.method -in 'initialize','notifications/initialized') { throw 'Repeated handshake' }
    switch ($request.method) {
        "initialize" {
            Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ protocolVersion = "2024-11-05"; capabilities = @{ tools = @{} }; serverInfo = @{ name = "fixture" } } }
        }
        "tools/list" {
            if ($InvalidList) {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ tools = "invalid" } }
                continue
            }
            Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ tools = @(
                @{ name = "shape"; description = "Return structured arguments"; inputSchema = (ConvertFrom-Json -InputObject $schema) },
                @{ name = "ping"; description = "Empty call"; inputSchema = @{ type = "object"; properties = @{} } },
                @{ name = "fail"; description = "Tool error"; inputSchema = @{} },
                @{ name = "rpc"; description = "RPC error"; inputSchema = @{} },
                @{ name = "malformed"; description = "Malformed RPC error"; inputSchema = @{} },
                @{ name = "malformed2"; description = "Malformed message"; inputSchema = @{} },
                @{ name = "malformed3"; description = "Duplicate message"; inputSchema = @{} },
                @{ name = "exit"; description = "Exit"; inputSchema = @{} },
                @{ name = "legacy"; description = 42 },
                @{ name = "withoutType"; inputSchema = @{ properties = @{} } },
                @{ name = "nullSchema"; inputSchema = $null },
                @{ name = "badType"; inputSchema = @{ type = "array" } },
                @{ name = "badSchema"; inputSchema = @("bad") },
                @{ name = 42 },
                42,
                $null
            ) } }
        }
        "tools/call" {
            if ($request.params.name -eq "rpc") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; error = @{ code = -32000; message = "RPC fixture failure" } }
            } elseif ($request.params.name -eq "malformed") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; error = "bad envelope" }
            } elseif ($request.params.name -eq "malformed2") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; error = @{ message = 42; data = "private data" } }
            } elseif ($request.params.name -eq "malformed3") {
                [Console]::Out.WriteLine(('{"jsonrpc":"2.0","id":' + $request.id + ',"error":{"message":"private","message":"private"}}'))
                [Console]::Out.Flush()
            } elseif ($request.params.name -eq "duplicate-result") {
                [Console]::Out.WriteLine(('{"jsonrpc":"2.0","id":' + $request.id + ',"result":{"content":[]},"result":{"content":[]}}'))
                [Console]::Out.Flush()
            } elseif ($request.params.name -eq "duplicate-error") {
                [Console]::Out.WriteLine(('{"jsonrpc":"2.0","id":' + $request.id + ',"error":{"message":"private"},"error":{"message":"private"}}'))
                [Console]::Out.Flush()
            } elseif ($request.params.name -eq "missing-result") {
                [Console]::Out.WriteLine(('{"jsonrpc":"2.0","id":' + $request.id + '}'))
                [Console]::Out.Flush()
            } elseif ($request.params.name -eq "null-result") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = $null }
            } elseif ($request.params.name -eq "bad-result") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = 42 }
            } elseif ($request.params.name -eq "missing-content") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{} }
            } elseif ($request.params.name -eq "bad-isError") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ content = @(); isError = "bad" } }
            } elseif ($request.params.name -eq "empty-content") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ content = @() } }
            } elseif ($request.params.name -eq "structured-content") {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ structuredContent = @{ answer = 42 } } }
            } elseif ($request.params.name -eq "exit") {
                exit 0
            } elseif ($request.params.name -eq "ping" -and
                ($null -eq $request.params.arguments -or @($request.params.arguments.PSObject.Properties).Count -ne 0)) {
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ isError = $true; content = @(@{ type = "text"; text = "ping requires an empty object" }) } }
            } else {
                $text = if ($request.params.name -eq "fail") {
                    "Fixture tool failure"
                } elseif ($request.params.name -eq "shape" -and $null -ne $request.params.arguments.payload.credentials.AccessToken) {
                    ConvertTo-Json -InputObject @{ value = ("echoed " + $request.params.arguments.payload.credentials.AccessToken) } -Depth 40 -Compress
                } else {
                    ConvertTo-Json -InputObject $request.params.arguments -Depth 40 -Compress
                }
                Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ isError = ($request.params.name -eq "fail"); content = @(@{ type = "text"; text = $text }) } }
            }
        }
    }
}
