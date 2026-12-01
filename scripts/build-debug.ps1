param(
    [string]$Runtime = "win-x64",
    [string]$Project = "Quickstart/Quickstart.csproj",
    [string]$Summary,
    [string[]]$Changes
)

$ErrorActionPreference = "Stop"
if (-not $Summary) {
    $Summary = Read-Host "本次 Debug 改动简述（例如：修复预览返回）"
}
$Summary = $Summary.Trim()
if (-not $Summary -or $Summary.Length -gt 40 -or $Summary -match '[<>:"/\\|?*\x00-\x1f]' -or $Runtime -notmatch '^[a-zA-Z0-9]+(-[a-zA-Z0-9]+)*$') {
    throw "请使用 1 至 40 字的单行改动简述，避开 Windows 文件名禁用字符，并使用有效的运行时名称。"
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = (Resolve-Path (Join-Path $repoRoot $Project)).Path
$debugRoot = Join-Path $repoRoot "artifacts\debug"
$archiveRoot = Join-Path $debugRoot "versions"
$staging = Join-Path $debugRoot ("obj\debug-stage-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $archiveRoot | Out-Null
try {
    dotnet build $projectPath -c Debug -r $Runtime -o $staging
    if ($LASTEXITCODE -ne 0) {
        throw "Debug build failed with exit code $LASTEXITCODE"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $staging "Quickstart.exe") -PathType Leaf)) {
        throw "Debug EXE missing from build output."
    }

    $now = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, "China Standard Time")
    $prefix = $now.ToString("yyyy-MM-dd_HHmmss")
    $details = if ($Changes) { $Changes } else { $Summary }
    @(
        "# $Summary"
        ""
        "生成时间（北京时间）：$($now.ToString('yyyy-MM-dd HH:mm:ss'))"
        "运行时：$Runtime"
        "构建结果：成功"
        "审核状态：待审核"
        ""
        "## 本次改动"
        ""
        $details | ForEach-Object { "- $_" }
    ) | Set-Content -LiteralPath (Join-Path $staging "构建记录.md") -Encoding UTF8

    # Move only complete builds into the archive. Reserve the name atomically.
    for ($sequence = 1; ; $sequence++) {
        $name = "{0}_{1:D3}_{2}_{3}" -f $prefix, $sequence, $Summary, $Runtime
        $destination = Join-Path $archiveRoot $name
        try {
            [IO.Directory]::Move($staging, $destination)
            break
        } catch [IO.IOException] {
            if (-not [IO.Directory]::Exists($destination)) { throw }
        }
    }
    Write-Host "Debug EXE: $(Join-Path $destination 'Quickstart.exe')"
} finally {
    $stageParent = Join-Path $debugRoot "obj"
    if ((Test-Path -LiteralPath $staging) -and (Split-Path -Parent (Resolve-Path -LiteralPath $staging).Path) -eq $stageParent) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}
