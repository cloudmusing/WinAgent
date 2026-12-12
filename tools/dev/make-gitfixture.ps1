# make-gitfixture.ps1 —— git 三态夹具（P1）：tmp/gitfixture 造 staged/modified/untracked
# 三态 + 中文文件名（验证 -z + UTF-8 原样输出链路）。tmp/ 被 .gitignore 忽略——夹具按需再生。
# 需要开发机 git；本脚本按 PS 5.1 + UTF-8 BOM 编写（部署机不跑 ps1，见 run-driver.ps1 头注）。
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSCommandPath))
$fx = Join-Path $root 'tmp\gitfixture'
if (Test-Path $fx) { Remove-Item $fx -Recurse -Force }
New-Item -ItemType Directory -Path $fx | Out-Null

Push-Location $fx
try {
    git init -q
    git config user.name "fixture"
    git config user.email "fixture@example.com"
    git config commit.gpgsign false

    # 提交基线三个文件（含中文文件名）
    "line1`nline2`nline3" | Out-File -Encoding utf8 "基线 文件.txt"
    "alpha" | Out-File -Encoding utf8 "keep.txt"
    "beta`nbeta" | Out-File -Encoding utf8 "to-modify.txt"
    git add -A
    git commit -q -m "baseline commit"

    # staged：修改后 add（暂存区与 HEAD 有差）
    "beta`nCHANGED-IN-INDEX" | Out-File -Encoding utf8 "to-modify.txt"
    git add "to-modify.txt"

    # modified：工作区再改（工作区与暂存区有差）
    "beta`nCHANGED-IN-INDEX`nWORKTREE-TOO" | Out-File -Encoding utf8 "to-modify.txt"

    # untracked：新文件不 add
    "new stuff" | Out-File -Encoding utf8 "新增 未跟踪.txt"

    Write-Output "GITFIXTURE-OK: $fx"
    exit 0
}
catch {
    Write-Output "GITFIXTURE-FAIL: $_"
    exit 1
}
finally {
    Pop-Location
}
