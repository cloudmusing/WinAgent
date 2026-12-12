# seed-mcp.ps1 —— MCP 示例配置种子（P3）：往 %AppData%\WinAgent\config.json 写 McpServers
# 示例（保留既有字段）。PS 5.1 + UTF-8 BOM；部署机（PS2.0）不跑 ps1——如需部署侧种配置
# 用 .cmd 变体手拼 JSON 或直接编辑 config.json。
$ErrorActionPreference = 'Stop'

$cfgPath = Join-Path $env:APPDATA 'WinAgent\config.json'
if (-not (Test-Path $cfgPath)) { Write-Output "SEED-FAIL: $cfgPath not found"; exit 1 }

$json = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json

# 清掉旧 McpServers 再加示例（幂等）
if ($json.PSObject.Properties.Name -contains 'McpServers') {
    $json.PSObject.Properties.Remove('McpServers')
}

$servers = @(
    [pscustomobject]@{
        Name = 'mock'
        Transport = 'stdio'
        Command = '<repo>\tools\mcpmock\mcpmock.exe'
        Args = @()
        Env = @{}
        Enabled = $true
        InitTimeoutSec = 20
        CallTimeoutSec = 30
        Trust = $false
    }
    [pscustomobject]@{
        Name = 'example-http'
        Transport = 'http'
        Url = 'http://127.0.0.1:8080/mcp'
        Headers = @{}
        Enabled = $false          # 示例：默认禁用
        InitTimeoutSec = 20
        CallTimeoutSec = 120
        Trust = $false
    }
)
Add-Member -InputObject $json -MemberType NoteProperty -Name McpServers -Value $servers

$json | ConvertTo-Json -Depth 8 | Out-File $cfgPath -Encoding utf8
Write-Output "SEED-OK: McpServers written to $cfgPath (mock=enabled, example-http=disabled)"
