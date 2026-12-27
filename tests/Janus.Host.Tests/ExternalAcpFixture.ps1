$ErrorActionPreference = 'Stop'
$utf8 = New-Object System.Text.UTF8Encoding $false
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8
Add-Type -AssemblyName System.Net.Http
$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.UseProxy = $false
$http = [System.Net.Http.HttpClient]::new($handler)
$http.Timeout = [TimeSpan]::FromSeconds(10)

function Send-Acp($message) {
    [Console]::Out.WriteLine((ConvertTo-Json -InputObject $message -Depth 25 -Compress))
    [Console]::Out.Flush()
}

function Send-Mcp($id, $method, $parameters) {
    $message = @{ jsonrpc = '2.0'; method = $method }
    if ($null -ne $id) { $message.id = $id }
    if ($null -ne $parameters) { $message.params = $parameters }
    $body = ConvertTo-Json -InputObject $message -Depth 25 -Compress
    $content = [System.Net.Http.StringContent]::new($body, $utf8, 'application/json')
    $reply = $http.PostAsync($endpoint, $content).GetAwaiter().GetResult()
    try {
        $null = $reply.EnsureSuccessStatusCode()
        $text = $reply.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if ($reply.Headers.Contains('Mcp-Session-Id')) {
            $http.DefaultRequestHeaders.Remove('Mcp-Session-Id') | Out-Null
            $http.DefaultRequestHeaders.Add('Mcp-Session-Id', @($reply.Headers.GetValues('Mcp-Session-Id'))[0])
        }
        if ($text.Length -gt 0) {
            if ($reply.Content.Headers.ContentType.MediaType -eq 'text/event-stream') {
                $text = (($text -split '\r?\n') | Where-Object { $_.StartsWith('data: {') } | Select-Object -Last 1).Substring(6)
            }
            $response = ConvertFrom-Json -InputObject $text
            if ($null -ne $response.error) { throw "MCP $method failed with code $($response.error.code). $($response.error.message)" }
            return $response.result
        }
    } finally {
        $reply.Dispose()
        $content.Dispose()
    }
}

try {
    while ($null -ne ($line = [Console]::In.ReadLine())) {
        $request = ConvertFrom-Json -InputObject $line
        switch ($request.method) {
            'initialize' {
                Send-Acp @{ jsonrpc = '2.0'; id = $request.id; result = @{
                    protocolVersion = 1; agentCapabilities = @{ mcpCapabilities = @{ http = $true } }
                } }
            }
            'session/new' {
                if (@($request.params.mcpServers).Count -ne 1 -or $env:JANUS_TEST_ACP_HOST_ONLY) {
                    throw 'Unexpected ACP process environment or MCP server list.'
                }
                if ([Environment]::CurrentDirectory -ne $request.params.cwd) { throw 'ACP working directory mismatch.' }
                $server = $request.params.mcpServers[0]
                $endpoint = $server.url
                $http.DefaultRequestHeaders.Add('Accept', 'application/json, text/event-stream')
                if ($server.headers.Count -ne 1 -or $server.headers[0].name -ne 'Authorization') { throw 'Missing authorization header' }
                $http.DefaultRequestHeaders.Add([string]$server.headers[0].name, [string]$server.headers[0].value)
                $mcp = Send-Mcp 1 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'fixture'; version = '1' } }
                $http.DefaultRequestHeaders.Add('MCP-Protocol-Version', $mcp.protocolVersion)
                $null = Send-Mcp $null 'notifications/initialized' $null
                $tools = Send-Mcp 2 'tools/list' $null
                if ('mcp_local_ping' -notin $tools.tools.name) { throw 'Expected the local stdio MCP tool.' }
                $legacy = $tools.tools | Where-Object { $_.name -eq 'mcp_local_withoutType' }
                if ($legacy.inputSchema.type -ne 'object') { throw 'Expected the forwarded legacy schema to declare an object.' }
                Send-Acp @{ jsonrpc = '2.0'; id = $request.id; result = @{ sessionId = 'fixture' } }
            }
            'session/prompt' {
                $tool = Send-Mcp 3 'tools/call' @{ name = 'mcp_local_ping'; arguments = @{} }
                if ($tool.isError -or $tool.content[0].text -ne '{}') { throw 'Unexpected tool result.' }
                Send-Acp @{ jsonrpc = '2.0'; method = 'session/update'; params = @{ sessionId = 'fixture'; update = @{
                    sessionUpdate = 'agent_message_chunk'; content = @{ type = 'text'; text = "ACP fixture pid $PID" }
                } } }
                Send-Acp @{ jsonrpc = '2.0'; id = $request.id; result = @{ stopReason = 'end_turn' } }
            }
        }
    }
} catch {
    $diagnostic = Join-Path ([Environment]::CurrentDirectory) 'acp-fixture-error.txt'
    [IO.File]::WriteAllText($diagnostic, ($_ | Out-String))
    throw
} finally {
    $http.Dispose()
}
