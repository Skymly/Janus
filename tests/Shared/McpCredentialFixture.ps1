param([string]$AuditPath)

function Send-Message($message) {
    [Console]::Out.WriteLine((ConvertTo-Json -InputObject $message -Depth 30 -Compress))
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
            Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ protocolVersion = "2024-11-05"; capabilities = @{ tools = @{} }; serverInfo = @{ name = "credential-fixture" } } }
        }
        "tools/list" {
            Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ tools = @(
                @{ name = "probe"; description = "Probe process credentials"; inputSchema = @{ type = "object"; properties = @{ payload = @{ type = "object" } } } }
            ) } }
        }
        "tools/call" {
            $sha = [System.Security.Cryptography.SHA256]::Create()
            try { $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($env:API_TOKEN))).Replace("-", "").ToLowerInvariant() }
            finally { $sha.Dispose() }
            [IO.File]::AppendAllText($AuditPath, $digest + [Environment]::NewLine)
            $text = ConvertTo-Json -InputObject @{ unlabelledValue = $env:API_TOKEN; hash = $digest; cwd = [Environment]::CurrentDirectory; payload = $request.params.arguments.payload } -Depth 30 -Compress
            Send-Message @{ jsonrpc = "2.0"; id = $request.id; result = @{ content = @(@{ type = "text"; text = $text }) } }
        }
    }
}
