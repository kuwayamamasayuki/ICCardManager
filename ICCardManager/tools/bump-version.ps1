# バージョンバンプ + PR作成 + 自動マージスクリプト
# 使用方法: pwsh.exe -File tools/bump-version.ps1 -NewVersion 1.25.1 [-DryRun] [-NoMerge]

param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$NewVersion,

    [switch]$DryRun,
    [switch]$NoMerge
)

$ErrorActionPreference = "Stop"

# UTF-8出力を強制（git log等の日本語文字化け防止）
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

# パスの設定
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = Split-Path -Parent $ScriptDir
. (Join-Path $ScriptDir "pr-checks.ps1")
$CsprojPath = Join-Path $ProjectRoot "src\ICCardManager\ICCardManager.csproj"
$ReadmePath = Join-Path $ProjectRoot "README.md"
$ChangelogPath = Join-Path $ProjectRoot "CHANGELOG.md"
$UserManualPath = Join-Path $ProjectRoot "docs\manual\ユーザーマニュアル.md"
$AdminManualPath = Join-Path $ProjectRoot "docs\manual\管理者マニュアル.md"
$ItGuidePath = Join-Path $ProjectRoot "docs\manual\IT担当者ガイド.md"
$QuickStartPath = Join-Path $ProjectRoot "docs\manual\かんたん導入ガイド.md"
$IntroPath = Join-Path $ProjectRoot "docs\manual\はじめに.md"
$UserManualBriefPath = Join-Path $ProjectRoot "docs\manual\ユーザーマニュアル概要版.md"
$DeveloperGuidePath = Join-Path $ProjectRoot "docs\manual\開発者ガイド.md"

$Today = Get-Date -Format "yyyy-MM-dd"
$TodayJp = Get-Date -Format "yyyy年M月"
$TodayJpFull = Get-Date -Format "yyyy年M月d日"

# ─────────────────────────────────────────────────
# ユーティリティ関数
# ─────────────────────────────────────────────────

function Write-Step {
    param([string]$Message)
    Write-Host "`n==> $Message" -ForegroundColor Cyan
}

function Write-Success {
    param([string]$Message)
    Write-Host "  ✓ $Message" -ForegroundColor Green
}

function Write-Warn {
    param([string]$Message)
    Write-Host "  ! $Message" -ForegroundColor Yellow
}

function Write-Fail {
    param([string]$Message)
    Write-Host "  ✗ $Message" -ForegroundColor Red
}

# gh コマンドのWSL2対応ラッパー
# pwsh.exe（Windowsプロセス）からはWSL側の /usr/bin/gh が見えないため、
# Windows側に gh が無ければ wsl.exe 経由で呼び出す
$script:UseWslGh = $false

function Initialize-GhCommand {
    if (Get-Command gh -ErrorAction SilentlyContinue) {
        return  # Windows側にghあり
    }
    # WSL側のghを確認
    $null = & wsl.exe which gh 2>$null
    if ($LASTEXITCODE -eq 0) {
        $script:UseWslGh = $true
    } else {
        Write-Fail "gh コマンドが見つかりません（Windows/WSL両方で未検出）"
        exit 1
    }
}

function Invoke-Gh {
    if ($script:UseWslGh) {
        & wsl.exe gh @args
    } else {
        & gh @args
    }
}

# ─────────────────────────────────────────────────
# 1. 前提チェック
# ─────────────────────────────────────────────────

Write-Step "前提条件チェック"

# git コマンド存在チェック
if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    Write-Fail "git コマンドが見つかりません"
    exit 1
}

# gh コマンド検出（WSL2フォールバック付き）
Initialize-GhCommand
if ($script:UseWslGh) {
    Write-Success "git 確認済み / gh 確認済み（WSL経由）"
} else {
    Write-Success "git / gh コマンド確認済み"
}

# 作業ツリーがcleanか
# プロジェクトディレクトリ配下のみチェック（gitリポジトリルートが親にある場合に対応）
$gitStatus = git -C $ProjectRoot status --porcelain -- .
if ($gitStatus) {
    Write-Fail "作業ツリーにコミットされていない変更があります"
    git -C $ProjectRoot status --short -- .
    exit 1
}
Write-Success "作業ツリーはクリーン"

# mainブランチ上か
$currentBranch = git -C $ProjectRoot rev-parse --abbrev-ref HEAD
if ($currentBranch -ne "main") {
    Write-Fail "mainブランチ上で実行してください（現在: $currentBranch）"
    exit 1
}
Write-Success "mainブランチ上"

# origin/mainと同期済みか
git -C $ProjectRoot fetch origin main --quiet 2>$null
$localHead = git -C $ProjectRoot rev-parse HEAD
$remoteHead = git -C $ProjectRoot rev-parse origin/main
if ($localHead -ne $remoteHead) {
    Write-Fail "ローカルのmainがorigin/mainと同期していません。git pullを実行してください"
    exit 1
}
Write-Success "origin/main と同期済み"

# ─────────────────────────────────────────────────
# 2. 前回タグ取得 & CHANGELOG自動生成
# ─────────────────────────────────────────────────

Write-Step "CHANGELOG自動生成"

$lastTag = git -C $ProjectRoot describe --tags --abbrev=0 2>$null
if (-not $lastTag) {
    Write-Warn "過去のタグが見つかりません。全コミットを対象にします"
    $logRange = "HEAD"
} else {
    Write-Success "前回タグ: $lastTag"
    $logRange = "$lastTag..HEAD"
}

# git log 取得
$commits = git -C $ProjectRoot log $logRange --oneline --no-merges

if (-not $commits) {
    Write-Fail "前回タグ以降のコミットがありません"
    exit 1
}

# Conventional commit prefix → 日本語カテゴリ
$categoryMap = [ordered]@{
    'feat'     = '新機能'
    'fix'      = 'バグ修正'
    'refactor' = 'リファクタリング'
    'docs'     = 'ドキュメント'
    'test'     = 'テスト'
    'perf'     = 'パフォーマンス'
}

# コミットを分類
$categorized = @{}
foreach ($key in $categoryMap.Keys) {
    $categorized[$key] = @()
}

foreach ($line in $commits) {
    # "abcdef0 type: message (#123)" or "abcdef0 type(scope): message (#123)"
    if ($line -match '^\w+\s+(feat|fix|refactor|docs|test|perf)(?:\([^)]*\))?:\s*(.+)$') {
        $type = $Matches[1]
        $message = $Matches[2].Trim()

        # issue番号を抽出（最初の #NNN）
        $issueRef = ""
        if ($message -match '#(\d+)') {
            $issueRef = "（#$($Matches[1])）"
            # メッセージからPRの (#NNN) を除去（末尾のもの）
            $message = $message -replace '\s*\(#\d+\)\s*$', ''
        }

        $entry = "- ${message}${issueRef}"
        $categorized[$type] += $entry
    }
    # chore: は除外、マッチしないものも除外
}

# CHANGELOGセクション生成
$changelogSection = "### v${NewVersion} (${Today})`n"

$hasEntries = $false
foreach ($key in $categoryMap.Keys) {
    if ($categorized[$key].Count -gt 0) {
        $hasEntries = $true
        $categoryName = $categoryMap[$key]
        $changelogSection += "`n**${categoryName}**`n"
        foreach ($entry in $categorized[$key]) {
            $changelogSection += "${entry}`n"
        }
    }
}

if (-not $hasEntries) {
    Write-Warn "分類可能なコミットがありません。手動でCHANGELOGを編集してください"
    $changelogSection += "`n（コミットメッセージからエントリを自動生成できませんでした）`n"
}

Write-Host "`n--- 生成されたCHANGELOGセクション ---" -ForegroundColor Magenta
Write-Host $changelogSection
Write-Host "--- ここまで ---`n" -ForegroundColor Magenta

# ─────────────────────────────────────────────────
# 3. 5ファイル更新
# ─────────────────────────────────────────────────

Write-Step "ファイル更新"

# 3a. csproj — Version / FileVersion / AssemblyVersion
$csprojContent = Get-Content $CsprojPath -Raw -Encoding UTF8
$csprojContent = $csprojContent -replace '<Version>[^<]+</Version>', "<Version>${NewVersion}</Version>"
$csprojContent = $csprojContent -replace '<FileVersion>[^<]+</FileVersion>', "<FileVersion>${NewVersion}.0</FileVersion>"
$csprojContent = $csprojContent -replace '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>${NewVersion}.0</AssemblyVersion>"
Write-Success "ICCardManager.csproj: ${NewVersion}"

# 3b. README.md — 最新バージョン行
$readmeContent = Get-Content $ReadmePath -Raw -Encoding UTF8
$readmeContent = $readmeContent -replace '最新バージョン: \*\*v[^*]+\*\* \([^)]+\)', "最新バージョン: **v${NewVersion}** (${Today})"
Write-Success "README.md: v${NewVersion} (${Today})"

# 3c. CHANGELOG.md — 既存 ### Unreleased があれば見出しを vX.Y.Z に昇格（手動キュレーション本文を正典とし、自動生成は本文が空の時のみフォールバック採用）、なければ新規挿入
# Issue: bump-version.ps1 が常に「# 更新履歴」直後にセクションを挿入していたため、
# 既存の Unreleased セクションが新バージョンと前バージョンの間に孤児化していた（v2.8.0/v2.8.1 で発生）
$changelogContent = Get-Content $ChangelogPath -Raw -Encoding UTF8

# 「### Unreleased」セクション（見出し行 + 次の ### 見出し or EOF までの本文）を検出
$unreleasedRegex = [regex]'(?ms)### Unreleased[ \t]*\r?\n(.*?)(?=\r?\n### |\z)'
$unreleasedMatch = $unreleasedRegex.Match($changelogContent)

if ($unreleasedMatch.Success) {
    # 既存 Unreleased を昇格: 見出しを vX.Y.Z (date) にリネームする。
    # 運用上、変更内容は PR ごとに ### Unreleased へ手動キュレーションされており、これが正典（SSOT）。
    # → 手動キュレーション本文がある場合はコミット由来の自動生成エントリを「追記しない」。
    #   以前は両方を残していたため毎リリースで二重記載が発生していた（v2.9.4 #1658 / v2.9.5 で手動整理した再発バグ）。
    # 本文が空の Unreleased（見出しだけ先置きされていた）場合に限り、フォールバックとして自動生成エントリを採用する。
    $unreleasedBody = $unreleasedMatch.Groups[1].Value.TrimEnd()
    $newSection = "### v${NewVersion} (${Today})"
    if ($unreleasedBody) {
        # 手動キュレーション済み → これを正典として採用し、自動生成は破棄（二重記載防止）
        $newSection += "`n${unreleasedBody}"
        Write-Success "CHANGELOG.md: 既存 ### Unreleased を v${NewVersion} へ昇格（手動キュレーション本文を採用。コミット由来の自動生成エントリは二重記載防止のため破棄）"
    } elseif ($hasEntries) {
        # Unreleased が空 → フォールバックでコミット由来エントリを採用
        $autoGenBody = ($changelogSection -replace '^### v[^\r\n]+\r?\n', '').TrimEnd()
        if ($autoGenBody) {
            $newSection += "`n${autoGenBody}"
        }
        Write-Success "CHANGELOG.md: 空の ### Unreleased を v${NewVersion} へ昇格（コミット由来の自動生成エントリを採用）"
    } else {
        Write-Success "CHANGELOG.md: ### Unreleased を v${NewVersion} へ昇格"
    }
    # 後続セクションとの間に空行を確保（lookahead が前方の `\n` を1つ食うため）
    $newSection += "`n"

    $changelogContent = $changelogContent.Substring(0, $unreleasedMatch.Index) +
                        $newSection +
                        $changelogContent.Substring($unreleasedMatch.Index + $unreleasedMatch.Length)
} else {
    # Unreleased セクションなし → 「# 更新履歴」直後に新規挿入
    $changelogContent = $changelogContent -replace '(# 更新履歴\r?\n)', "`$1`n${changelogSection}`n"
    Write-Success "CHANGELOG.md: セクション挿入"
}

# 3d. ユーザーマニュアル — バージョン + 最終更新日
$userManualContent = Get-Content $UserManualPath -Raw -Encoding UTF8
$userManualContent = $userManualContent -replace '\*\*バージョン\*\*: [^\r\n]+', "**バージョン**: ${NewVersion}"
$userManualContent = $userManualContent -replace '\*\*最終更新日\*\*: [^\r\n]+', "**最終更新日**: ${TodayJp}"
Write-Success "ユーザーマニュアル.md: ${NewVersion}"

# 3e. 管理者マニュアル — バージョン + 最終更新日
$adminManualContent = Get-Content $AdminManualPath -Raw -Encoding UTF8
$adminManualContent = $adminManualContent -replace '\*\*バージョン\*\*: [^\r\n]+', "**バージョン**: ${NewVersion}"
$adminManualContent = $adminManualContent -replace '\*\*最終更新日\*\*: [^\r\n]+', "**最終更新日**: ${TodayJp}"
Write-Success "管理者マニュアル.md: ${NewVersion}"

# 3e2. IT担当者ガイド — バージョン + 最終更新日
$itGuideContent = Get-Content $ItGuidePath -Raw -Encoding UTF8
$itGuideContent = $itGuideContent -replace '\*\*バージョン\*\*: [^\r\n]+', "**バージョン**: ${NewVersion}"
$itGuideContent = $itGuideContent -replace '\*\*最終更新日\*\*: [^\r\n]+', "**最終更新日**: ${TodayJp}"
Write-Success "IT担当者ガイド.md: ${NewVersion}"

# 3f. かんたん導入ガイド — バージョン + 最終更新日（Issue #1462）
$quickStartContent = Get-Content $QuickStartPath -Raw -Encoding UTF8
$quickStartContent = $quickStartContent -replace '\*\*バージョン\*\*: [^\r\n]+', "**バージョン**: ${NewVersion}"
$quickStartContent = $quickStartContent -replace '\*\*最終更新日\*\*: [^\r\n]+', "**最終更新日**: ${TodayJp}"
Write-Success "かんたん導入ガイド.md: ${NewVersion}"

# 3g. はじめに — バージョン + 最終更新日（Issue #1462）
$introContent = Get-Content $IntroPath -Raw -Encoding UTF8
$introContent = $introContent -replace '\*\*バージョン\*\*: [^\r\n]+', "**バージョン**: ${NewVersion}"
$introContent = $introContent -replace '\*\*最終更新日\*\*: [^\r\n]+', "**最終更新日**: ${TodayJp}"
Write-Success "はじめに.md: ${NewVersion}"

# 3h. ユーザーマニュアル概要版 — バージョン + 最終更新日（Issue #1462）
$userManualBriefContent = Get-Content $UserManualBriefPath -Raw -Encoding UTF8
$userManualBriefContent = $userManualBriefContent -replace '\*\*バージョン\*\*: [^\r\n]+', "**バージョン**: ${NewVersion}"
$userManualBriefContent = $userManualBriefContent -replace '\*\*最終更新日\*\*: [^\r\n]+', "**最終更新日**: ${TodayJp}"
Write-Success "ユーザーマニュアル概要版.md: ${NewVersion}"

# 3i. 開発者ガイド — バージョン + 最終更新日（日付までの詳細形式、Issue #1462）
$developerGuideContent = Get-Content $DeveloperGuidePath -Raw -Encoding UTF8
$developerGuideContent = $developerGuideContent -replace '\*\*バージョン\*\*: [^\r\n]+', "**バージョン**: ${NewVersion}"
$developerGuideContent = $developerGuideContent -replace '\*\*最終更新日\*\*: [^\r\n]+', "**最終更新日**: ${TodayJpFull}"
Write-Success "開発者ガイド.md: ${NewVersion}"

# ─────────────────────────────────────────────────
# 4. DryRun: 差分表示して終了
# ─────────────────────────────────────────────────

if ($DryRun) {
    Write-Step "DryRunモード: 変更をプレビュー中（ファイルは変更しません）"

    # 一時的にファイルを書き出して差分表示
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "bump-version-preview"
    if (Test-Path $tempDir) { Remove-Item $tempDir -Recurse -Force }
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

    $files = @(
        @{ Path = $CsprojPath;           Content = $csprojContent },
        @{ Path = $ReadmePath;           Content = $readmeContent },
        @{ Path = $ChangelogPath;        Content = $changelogContent },
        @{ Path = $UserManualPath;       Content = $userManualContent },
        @{ Path = $AdminManualPath;      Content = $adminManualContent },
        @{ Path = $ItGuidePath;          Content = $itGuideContent },
        @{ Path = $QuickStartPath;       Content = $quickStartContent },
        @{ Path = $IntroPath;            Content = $introContent },
        @{ Path = $UserManualBriefPath;  Content = $userManualBriefContent },
        @{ Path = $DeveloperGuidePath;   Content = $developerGuideContent }
    )

    foreach ($file in $files) {
        $relativePath = [System.IO.Path]::GetRelativePath($ProjectRoot, $file.Path)
        $tempFile = Join-Path $tempDir (Split-Path -Leaf $file.Path)
        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        [System.IO.File]::WriteAllText($tempFile, $file.Content, $utf8NoBom)
        Write-Host "`n--- $relativePath ---" -ForegroundColor Yellow
        git diff --no-index -- $file.Path $tempFile 2>$null
        if ($LASTEXITCODE -eq 0) {
            Write-Host "  （変更なし）"
        }
    }

    Remove-Item $tempDir -Recurse -Force
    Write-Host "`n[DryRun] 変更は適用されませんでした。" -ForegroundColor Yellow
    exit 0
}

# ─────────────────────────────────────────────────
# 5. ファイル書き出し
# ─────────────────────────────────────────────────

Write-Step "ファイル書き出し"

# BOM無しUTF-8で書き出し
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($CsprojPath, $csprojContent, $utf8NoBom)
[System.IO.File]::WriteAllText($ReadmePath, $readmeContent, $utf8NoBom)
[System.IO.File]::WriteAllText($ChangelogPath, $changelogContent, $utf8NoBom)
[System.IO.File]::WriteAllText($UserManualPath, $userManualContent, $utf8NoBom)
[System.IO.File]::WriteAllText($AdminManualPath, $adminManualContent, $utf8NoBom)
[System.IO.File]::WriteAllText($ItGuidePath, $itGuideContent, $utf8NoBom)
[System.IO.File]::WriteAllText($QuickStartPath, $quickStartContent, $utf8NoBom)
[System.IO.File]::WriteAllText($IntroPath, $introContent, $utf8NoBom)
[System.IO.File]::WriteAllText($UserManualBriefPath, $userManualBriefContent, $utf8NoBom)
[System.IO.File]::WriteAllText($DeveloperGuidePath, $developerGuideContent, $utf8NoBom)
Write-Success "10ファイルを更新しました"

# ─────────────────────────────────────────────────
# 6. ブランチ作成・コミット・プッシュ・PR作成
# ─────────────────────────────────────────────────

Write-Step "Git操作"

$branchName = "chore/bump-version-${NewVersion}"

git -C $ProjectRoot checkout -b $branchName
Write-Success "ブランチ作成: $branchName"

$filesToAdd = @(
    $CsprojPath,
    $ReadmePath,
    $ChangelogPath,
    $UserManualPath,
    $AdminManualPath,
    $ItGuidePath,
    $QuickStartPath,
    $IntroPath,
    $UserManualBriefPath,
    $DeveloperGuidePath
)
foreach ($f in $filesToAdd) {
    git -C $ProjectRoot add $f
}

$commitMessage = "chore: バージョンを v${NewVersion} に更新"
git -C $ProjectRoot commit -m $commitMessage
Write-Success "コミット: $commitMessage"

git -C $ProjectRoot push -u origin $branchName
Write-Success "プッシュ完了"

Write-Step "PR作成"

$prBody = @"
## Summary
- バージョンを v${NewVersion} に更新
- CHANGELOG.md に v${NewVersion} セクションを追加

## 更新ファイル
- ``src/ICCardManager/ICCardManager.csproj``
- ``README.md``
- ``CHANGELOG.md``
- ``docs/manual/ユーザーマニュアル.md``
- ``docs/manual/管理者マニュアル.md``
- ``docs/manual/IT担当者ガイド.md``
- ``docs/manual/かんたん導入ガイド.md``
- ``docs/manual/はじめに.md``
- ``docs/manual/ユーザーマニュアル概要版.md``
- ``docs/manual/開発者ガイド.md``
"@

# WSL経由の場合、--body に複数行文字列を渡すとbashがバッククォート内の
# ファイルパスをコマンド置換として解釈してしまうため、--body-file - で
# stdin経由で渡す
if ($script:UseWslGh) {
    $prUrl = $prBody | & wsl.exe gh pr create `
        --title $commitMessage `
        --body-file - `
        --base main `
        --head $branchName
} else {
    $prUrl = Invoke-Gh pr create `
        --title $commitMessage `
        --body $prBody `
        --base main `
        --head $branchName
}

Write-Host ""
Write-Success "PR作成完了: $prUrl"

# ─────────────────────────────────────────────────
# 7. CIチェック待ち + 自動マージ
# ─────────────────────────────────────────────────

if ($NoMerge) {
    Write-Warn "自動マージをスキップ（-NoMerge）"
    Write-Host "`n次のステップ:" -ForegroundColor Cyan
    Write-Host "  1. GitHubでPRをレビュー・マージ"
    Write-Host "  2. pwsh.exe -File tools/publish-release.ps1 -Version ${NewVersion}"
} else {
    Write-Step "CIチェック待ち + 自動マージ"

    # PRのチェック完了を待機（最大30分。ci.yml のジョブの timeout-minutes と同じ）。
    # main のルールセットが CI の成功を必須にしているので、完了を待たずにマージを試みても拒否される（Issue #2502）
    $maxWaitSeconds = 1800
    $waitInterval = 15
    $elapsed = 0
    $checkState = 'pending'

    Write-Host "  CIチェックの完了を待機中..." -ForegroundColor Gray

    while ($true) {
        $checksOutput = @(Invoke-Gh pr checks $branchName --repo (git -C $ProjectRoot remote get-url origin) 2>&1 | ForEach-Object { "$_" })
        $checkState = Get-PrCheckState -Lines $checksOutput
        if ($checkState -ne 'pending' -or $elapsed -ge $maxWaitSeconds) {
            break
        }

        Start-Sleep -Seconds $waitInterval
        $elapsed += $waitInterval
        Write-Host "  ... ${elapsed}秒経過" -ForegroundColor Gray
    }

    if ($checkState -ne 'pass') {
        if ($checkState -eq 'fail') {
            Write-Fail "CIチェックが失敗しました"
        } else {
            Write-Fail "CIチェックが${maxWaitSeconds}秒以内に完了しませんでした"
        }
        Write-Host ($checksOutput -join "`n") -ForegroundColor Red
        Write-Host "`
CIが成功してから（失敗していれば修正または再実行の後）、以下でマージしてください:" -ForegroundColor Yellow
        Write-Host "  gh pr merge $branchName --squash --delete-branch" -ForegroundColor Yellow
        exit 1
    }

    # squashマージ + ブランチ削除
    Invoke-Gh pr merge $branchName --squash --delete-branch
    if ($LASTEXITCODE -ne 0) {
        Write-Fail "PRのマージに失敗しました"
        Write-Host "  手動でマージしてください: gh pr merge $branchName --squash --delete-branch" -ForegroundColor Yellow
        exit 1
    }

    Write-Success "PRをマージしました"

    # mainに戻って最新化
    git -C $ProjectRoot checkout main
    git -C $ProjectRoot pull origin main
    Write-Success "mainブランチを最新化しました"

    Write-Host "`n次のステップ:" -ForegroundColor Cyan
    Write-Host "  pwsh.exe -File tools/publish-release.ps1 -Version ${NewVersion}"
}
