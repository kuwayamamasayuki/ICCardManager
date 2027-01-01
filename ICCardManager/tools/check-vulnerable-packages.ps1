# 依存パッケージの既知の脆弱性を調べ、見つかれば失敗させる（Issue #2501）。
# vulnerability-scan.yml と /release の事前チェックが使う。手元では ICCardManager で dotnet restore の後に
#   powershell.exe -ExecutionPolicy Bypass -File ./tools/check-vulnerable-packages.ps1
# 終了コード: 0 = 脆弱性なし / 1 = 脆弱性あり / 2 = 判定できない（「脆弱性なし」とは扱わない）
#
# dotnet list package の表（文字列）ではなく JSON の構造を読む。以前は正規表現で表を読んでおり、推移的依存の表には
# 「要求済み」の版の列が無いため、推移的依存だけの脆弱性を検出してもジョブが成功で終わっていた。
#
# 単体テストは Windows PowerShell 5.1 で実行するため、このファイルは BOM 付き UTF-8 で保存し、
# 5.1 で使えない構文（?? / 三項演算子など）を書かない。
param(
    # dotnet を実行せず、保存済みの JSON を判定する（単体テスト用）
    [string]$JsonPath
)

$ErrorActionPreference = 'Stop'

# 脆弱性の情報を持つ取得元。これ以外（フォルダーの取得元など）だけを調べた結果は、脆弱なパッケージがあっても空になる
$VulnerabilitySourcePattern = '^https://api\.nuget\.org/v3/'

try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { Write-Verbose "出力の文字コードを変えられません: $_" }

function Invoke-VulnerabilityList {
    # 標準出力だけを UTF-8 で読む。標準エラーは混ぜず（JSON が壊れる）、そのままログへ流す
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = 'dotnet'
    $psi.Arguments = 'list package --vulnerable --include-transitive --format json'
    $psi.WorkingDirectory = Split-Path -Parent $PSScriptRoot
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $process = [System.Diagnostics.Process]::Start($psi)
    $text = $process.StandardOutput.ReadToEnd()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) {
        throw "dotnet list package が終了コード $($process.ExitCode) で失敗しました。先に dotnet restore を実行したか、nuget.org へ接続できるかを確認してください。出力:`n$text"
    }
    return $text
}

# JSON の配列のプロパティを読む。無い・null なら 0 件（@($null) は 1 件になるため除く）
function Get-Entries {
    param($Owner, [string]$Name)
    return @($Owner.$Name | Where-Object { $null -ne $_ })
}

# 脆弱なパッケージの一覧を返す。判定できない入力は例外にする
function Get-VulnerablePackages {
    param([string]$Json)

    try {
        $report = ConvertFrom-Json -InputObject $Json
    } catch {
        throw "dotnet list package の出力を JSON として読めません: $($_.Exception.Message)"
    }
    if ($null -eq $report -or $report.version -ne 1) {
        throw "dotnet list package の JSON の形式が想定（version 1）と違います。SDK の更新で形式が変わっていないか確認してください。"
    }

    # 実行時の引数が JSON に載る。--include-transitive が落ちると、推移的依存だけの脆弱性が空の結果（＝脆弱性なし）に見える
    foreach ($option in @('--vulnerable', '--include-transitive')) {
        if (@("$($report.parameters)" -split '\s+') -notcontains $option) {
            throw "dotnet list package が $option を付けずに実行されています（parameters: $($report.parameters)）。"
        }
    }

    foreach ($problem in (Get-Entries $report 'problems')) {
        if ($problem.level -ne 'warning') {
            throw "dotnet list package が問題を報告しました（$($problem.project)）: $($problem.text)"
        }
        Write-Host "::warning::$($problem.project): $($problem.text)"
    }

    if (@(Get-Entries $report 'sources' | Where-Object { $_ -match $VulnerabilitySourcePattern }).Count -eq 0) {
        throw "脆弱性の情報を持つ取得元（nuget.org）を調べていません。nuget.config の packageSources を確認してください。"
    }

    $projects = @(Get-Entries $report 'projects')
    if ($projects.Count -eq 0) {
        throw "調べたプロジェクトが 0 件です。ソリューションのあるフォルダーで実行しているか確認してください。"
    }

    foreach ($project in $projects) {
        foreach ($framework in (Get-Entries $project 'frameworks')) {
            # --vulnerable の結果には脆弱なパッケージだけが載る。載っているものは、重大度を読めなくても脆弱とみなす
            $listed = 0
            foreach ($kind in @(@('topLevelPackages', '直接'), @('transitivePackages', '推移的'))) {
                foreach ($package in (Get-Entries $framework $kind[0])) {
                    $listed++
                    [pscustomobject]@{
                        Project    = [string]$project.path
                        Framework  = [string]$framework.framework
                        Kind       = $kind[1]
                        Id         = [string]$package.id
                        Version    = [string]$package.resolvedVersion
                        Severities = @(Get-Entries $package 'vulnerabilities' | ForEach-Object { $_.severity }) -join ', '
                        Advisories = @(Get-Entries $package 'vulnerabilities' | ForEach-Object { $_.advisoryurl }) -join ' '
                    }
                }
            }
            if ($listed -eq 0) {
                throw "$($project.path) の結果からパッケージを読み取れません。JSON の形式が変わっていないか確認してください。"
            }
        }
    }
}

try {
    if ($JsonPath) {
        $json = [System.IO.File]::ReadAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($JsonPath))
    } else {
        $json = Invoke-VulnerabilityList
    }
    Write-Host $json
    $found = @(Get-VulnerablePackages -Json $json)
} catch {
    Write-Host "::error::脆弱性の有無を判定できませんでした（「脆弱性なし」ではありません）。$($_.Exception.Message)"
    exit 2
}

if ($found.Count -eq 0) {
    Write-Host "既知の脆弱性を持つパッケージはありません。"
    exit 0
}

foreach ($package in $found) {
    Write-Host "::error::$($package.Id) $($package.Version)（$($package.Kind)依存）に既知の脆弱性があります。重大度: $($package.Severities) $($package.Advisories) [$($package.Project) $($package.Framework)]"
}
Write-Host "対応手順と期限は ICCardManager/docs/manual/開発者ガイド.md の §5.7 を参照してください。"
exit 1
