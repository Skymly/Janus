param([string]$AuditPath)

function Send-Message($message) {
    [Console]::Out.WriteLine((ConvertTo-Json -InputObject $message -Depth 30 -Compress))
    [Console]::Out.Flush()
}

while ($null -ne ($line = [Console]::In.ReadLine())) {
    $request = ConvertFrom-Json -InputObject $line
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
