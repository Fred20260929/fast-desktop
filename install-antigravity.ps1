param(
    [string]$ConfigRoot = (Join-Path $env:USERPROFILE ".gemini\config"),
    [switch]$SkipBuild,
    [switch]$NoSkill,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"

$repoDir = $PSScriptRoot
$buildScript = Join-Path $repoDir "build.ps1"
$exePath = Join-Path $repoDir "fast-desktop-v6.exe"
$skillSrc = Join-Path $repoDir "skills\fast-desktop-ops\SKILL.md"

if (-not $SkipBuild) {
    if ($DryRun) {
        Write-Host "[DryRun] 将执行构建脚本: $buildScript"
    } else {
        if (-not (Test-Path $buildScript)) {
            throw "未找到构建脚本: $buildScript"
        }
        Write-Host "正在编译 fast-desktop-v6.exe..."
        & $buildScript
        if ($LASTEXITCODE -ne 0) {
            throw "build.ps1 执行失败，退出码: $LASTEXITCODE"
        }
    }
}

if (-not (Test-Path $exePath)) {
    if ($DryRun -and $SkipBuild) {
        Write-Host "[DryRun] 跳过检查未编译的可执行文件: $exePath"
    } else {
        throw "未找到可执行文件: $exePath（请先运行 .\build.ps1 或移除 -SkipBuild 参数）"
    }
}

$mcpPath = Join-Path $ConfigRoot "mcp_config.json"
$skillDstDir = Join-Path $ConfigRoot "skills\fast-desktop-ops"
$skillDst = Join-Path $skillDstDir "SKILL.md"

$config = $null
if (Test-Path $mcpPath) {
    $raw = [System.IO.File]::ReadAllText($mcpPath, [System.Text.Encoding]::UTF8)
    if (-not [string]::IsNullOrWhiteSpace($raw)) {
        $config = $raw | ConvertFrom-Json
    }
}

if ($null -eq $config) {
    $config = [ordered]@{}
}

$entry = [ordered]@{
    command = $exePath
    args    = @("--v6")
}

if ($config -is [System.Management.Automation.PSCustomObject]) {
    if ($null -eq $config.PSObject.Properties["mcpServers"]) {
        $config | Add-Member -MemberType NoteProperty -Name "mcpServers" -Value ([ordered]@{})
    }
    $servers = $config.mcpServers
    if ($servers -is [System.Management.Automation.PSCustomObject]) {
        if ($null -ne $servers.PSObject.Properties["fast-desktop"]) {
            $servers."fast-desktop" = $entry
        } else {
            $servers | Add-Member -MemberType NoteProperty -Name "fast-desktop" -Value $entry
        }
    } elseif ($servers -is [System.Collections.IDictionary]) {
        $servers["fast-desktop"] = $entry
    } else {
        $config.mcpServers = [ordered]@{
            "fast-desktop" = $entry
        }
    }
} elseif ($config -is [System.Collections.IDictionary]) {
    if (-not $config.Contains("mcpServers") -or $null -eq $config["mcpServers"]) {
        $config["mcpServers"] = [ordered]@{}
    }
    $config["mcpServers"]["fast-desktop"] = $entry
} else {
    throw "无法解析现有的 mcp_config.json 顶层 JSON 对象: $mcpPath"
}

$jsonOut = ($config | ConvertTo-Json -Depth 10) + "`r`n"
$backupPath = $null

if ($DryRun) {
    Write-Host "[DryRun] 目标配置目录: $ConfigRoot"
    Write-Host "[DryRun] 将写入 MCP 配置: $mcpPath"
    Write-Host "[DryRun] fast-desktop 条目:"
    Write-Host ($entry | ConvertTo-Json -Depth 5)
    if (-not $NoSkill) {
        Write-Host "[DryRun] 将安装技能文件: $skillSrc -> $skillDst"
    }
    exit 0
}

if (-not (Test-Path $ConfigRoot)) {
    New-Item -ItemType Directory -Force -Path $ConfigRoot | Out-Null
}

if (Test-Path $mcpPath) {
    $backupPath = Join-Path $ConfigRoot ("mcp_config.json.before-fast-desktop-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".bak")
    Copy-Item -Path $mcpPath -Destination $backupPath -Force
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($mcpPath, $jsonOut, $utf8NoBom)

if (-not $NoSkill) {
    if (-not (Test-Path $skillSrc)) {
        throw "未找到技能文件: $skillSrc"
    }
    if (-not (Test-Path $skillDstDir)) {
        New-Item -ItemType Directory -Force -Path $skillDstDir | Out-Null
    }
    Copy-Item -Path $skillSrc -Destination $skillDst -Force
}

Write-Host ""
Write-Host "=== fast-desktop v6 已成功部署到 Antigravity ===" -ForegroundColor Green
Write-Host "可执行文件 : $exePath"
Write-Host "MCP 配置   : $mcpPath"
if ($backupPath) {
    Write-Host "原配置备份 : $backupPath"
}
if (-not $NoSkill) {
    Write-Host "技能文件   : $skillDst"
} else {
    Write-Host "技能文件   : 已跳过 (-NoSkill)"
}
Write-Host ""
Write-Host "请完全重启 Antigravity IDE 或 agy，使新的 MCP 服务与技能生效。" -ForegroundColor Yellow
