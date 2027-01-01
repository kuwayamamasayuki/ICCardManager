# PR の CI チェックの状態の判定（Issue #2502）。bump-version.ps1 から dot-source する。
# 単体テストは Windows PowerShell 5.1 で読み込むため、このファイルは BOM 付き UTF-8 で保存し、
# 5.1 で使えない構文（?? / 三項演算子など）を書かない。

# main のルールセットがマージの条件にしているチェック（ci.yml の集約ジョブの名前）
$RequiredCheckName = 'ci-result'

# gh pr checks の出力（1 行 1 チェック・タブ区切りで「名前・状態・時間・URL」）から状態を返す。
#   fail    … 失敗または取り消されたチェックがある
#   pass    … 必須のチェックが成功し、ほかに実行中のチェックも無い
#   pending … それ以外（必須のチェックがまだ現れていない場合を含む）
# gh の終了コードは見ない。集約ジョブは先に動くジョブが終わるまで一覧に現れないことがあり、その間は
# 「現れているチェックがすべて成功」で終了コードが 0 になり得る。
function Get-PrCheckState {
    param([string[]]$Lines)
    $requiredPassed = $false
    $pending = $false
    foreach ($line in $Lines) {
        $columns = "$line" -split "`t"
        if ($columns.Count -lt 2) { continue }
        switch ($columns[1].Trim()) {
            { $_ -in @('fail', 'cancel') } { return 'fail' }
            'pass' { if ($columns[0].Trim() -eq $RequiredCheckName) { $requiredPassed = $true } }
            'skipping' { }
            default { $pending = $true }
        }
    }
    if ($requiredPassed -and -not $pending) { return 'pass' }
    return 'pending'
}
