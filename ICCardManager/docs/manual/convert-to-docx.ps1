# マニュアル Word変換スクリプト
# 使用方法:
#   .\convert-to-docx.ps1              # 全マニュアルを変換（更新があるもののみ）
#   .\convert-to-docx.ps1 -Force       # 全マニュアルを強制変換
#   .\convert-to-docx.ps1 -Target user # ユーザーマニュアルのみ変換
#   .\convert-to-docx.ps1 -Target it   # IT担当者ガイドのみ変換
#   .\convert-to-docx.ps1 -Target user-summary # ユーザーマニュアル概要版のみ変換
#   .\convert-to-docx.ps1 -NoMermaid   # Mermaidフィルターを使用しない
#   .\convert-to-docx.ps1 -Version 1.13.0  # バージョン文字列を注入して変換
# 前提条件:
#   1. pandocがインストールされていること
#      インストール: winget install pandoc または https://pandoc.org/installing.html
#   2. Mermaid図をレンダリングする場合、mermaid-filterが必要
#      インストール: npm install -g mermaid-filter
#   3. ページ番号・余白を設定する場合、リファレンスドキュメントが必要
#      作成: .\create-reference-doc.ps1 を実行

param(
    [ValidateSet("all", "intro", "user", "user-summary", "admin", "quickstart", "it", "dev")]
    [string]$Target = "all",
    [switch]$Force,
    [switch]$NoMermaid,
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"

# Issue #600: テーブル罫線の後処理
# pandocが生成するdocxのテーブルには罫線が含まれないことがある。
# --reference-doc のテーブルスタイル継承はpandocバージョンにより挙動が異なるため、
# 生成後にdocx（ZIPアーカイブ）内のXMLを直接編集して罫線を確実に付与する。
function Set-TableCellVerticalCenter {
    param([string]$DocxPath)

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $archive = [System.IO.Compression.ZipFile]::Open(
        $DocxPath, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $entry = $archive.GetEntry("word/document.xml")
        if (-not $entry) { return 0 }

        $stream = $entry.Open()
        $xml = New-Object System.Xml.XmlDocument
        $xml.PreserveWhitespace = $true
        $xml.Load($stream)
        $stream.Dispose()

        $ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
        $nsm = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
        $nsm.AddNamespace("w", $ns)

        $cellCount = 0
        $tcNodes = $xml.SelectNodes("//w:tc", $nsm)

        foreach ($tc in $tcNodes) {
            $tcPr = $tc.SelectSingleNode("w:tcPr", $nsm)
            if (-not $tcPr) {
                $tcPr = $xml.CreateElement("w", "tcPr", $ns)
                $tc.PrependChild($tcPr) | Out-Null
            }

            $vAlign = $tcPr.SelectSingleNode("w:vAlign", $nsm)
            if (-not $vAlign) {
                $vAlign = $xml.CreateElement("w", "vAlign", $ns)
                $tcPr.AppendChild($vAlign) | Out-Null
            }
            # 3 引数の SetAttribute は設定した値を返すので捨てる（捨てないと関数の戻り値＝件数に混ざる。Issue #2241）
            [void]$vAlign.SetAttribute("val", $ns, "center")
            $cellCount++
        }

        if ($cellCount -gt 0) {
            $entry.Delete()
            $newEntry = $archive.CreateEntry(
                "word/document.xml", [System.IO.Compression.CompressionLevel]::Optimal)
            $newStream = $newEntry.Open()
            $xml.Save($newStream)
            $newStream.Dispose()
        }

        return $cellCount
    }
    finally {
        $archive.Dispose()
    }
}

# 本文で使っているのに定義の無い段落スタイルを、標準スタイルをそのまま継ぐ形で補う（Issue #2506）。
# pandoc は表のセルや箇条書きに Compact、段落の先頭に FirstParagraph 等を使うが、--reference-doc のファイルには定義が無い。
# Word は標準スタイルで表示するので見た目は変わらない。LibreOffice は定義が無いと、セルの中身を表の外へ出し、
# 箇条書きの記号を落とした PDF を作る。
function Add-MissingParagraphStyles {
    param([string]$DocxPath)

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
    $archive = [System.IO.Compression.ZipFile]::Open(
        $DocxPath, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $parts = @{}
        foreach ($name in @("word/document.xml", "word/styles.xml")) {
            $entry = $archive.GetEntry($name)
            if (-not $entry) { throw "$DocxPath に $name がありません" }
            $xml = New-Object System.Xml.XmlDocument
            $xml.PreserveWhitespace = $true
            $stream = $entry.Open()
            $xml.Load($stream)
            $stream.Dispose()
            $parts[$name] = $xml
        }

        $styles = $parts["word/styles.xml"]
        $nsm = New-Object System.Xml.XmlNamespaceManager($styles.NameTable)
        $nsm.AddNamespace("w", $ns)
        $defined = @($styles.SelectNodes("/w:styles/w:style/@w:styleId", $nsm) | ForEach-Object { $_.Value })
        $default = $styles.SelectSingleNode("/w:styles/w:style[@w:type='paragraph' and @w:default='1']/@w:styleId", $nsm)
        $documentNsm = New-Object System.Xml.XmlNamespaceManager($parts["word/document.xml"].NameTable)
        $documentNsm.AddNamespace("w", $ns)
        $missing = @($parts["word/document.xml"].SelectNodes("//w:pStyle/@w:val", $documentNsm) |
            ForEach-Object { $_.Value } | Where-Object { $defined -cnotcontains $_ } | Sort-Object -Unique)

        foreach ($styleId in $missing) {
            $style = $styles.CreateElement("w", "style", $ns)
            [void]$style.SetAttribute("type", $ns, "paragraph")
            [void]$style.SetAttribute("customStyle", $ns, "1")
            [void]$style.SetAttribute("styleId", $ns, $styleId)
            $name = $styles.CreateElement("w", "name", $ns)
            [void]$name.SetAttribute("val", $ns, $styleId)
            [void]$style.AppendChild($name)
            if ($default) {
                $basedOn = $styles.CreateElement("w", "basedOn", $ns)
                [void]$basedOn.SetAttribute("val", $ns, $default.Value)
                [void]$style.AppendChild($basedOn)
            }
            [void]$styles.DocumentElement.AppendChild($style)
        }

        if ($missing.Count -gt 0) {
            $archive.GetEntry("word/styles.xml").Delete()
            $newStream = $archive.CreateEntry(
                "word/styles.xml", [System.IO.Compression.CompressionLevel]::Optimal).Open()
            $styles.Save($newStream)
            $newStream.Dispose()
        }

        return $missing.Count
    }
    finally {
        $archive.Dispose()
    }
}

function Add-TableBordersToDocx {
    param([string]$DocxPath)

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $archive = [System.IO.Compression.ZipFile]::Open(
        $DocxPath, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $entry = $archive.GetEntry("word/document.xml")
        if (-not $entry) { return 0 }

        # XMLを読み込み
        $stream = $entry.Open()
        $xml = New-Object System.Xml.XmlDocument
        $xml.PreserveWhitespace = $true
        $xml.Load($stream)
        $stream.Dispose()

        $ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
        $nsm = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
        $nsm.AddNamespace("w", $ns)

        $tableCount = 0
        $tblPrNodes = $xml.SelectNodes("//w:tblPr", $nsm)

        foreach ($tblPr in $tblPrNodes) {
            # 既に罫線定義がある場合はスキップ
            $existingBorders = $tblPr.SelectSingleNode("w:tblBorders", $nsm)
            if ($existingBorders) { continue }

            # tblBordersを作成（黒・単線・0.5pt）
            $tblBorders = $xml.CreateElement("w", "tblBorders", $ns)

            foreach ($side in @("top", "left", "bottom", "right", "insideH", "insideV")) {
                $border = $xml.CreateElement("w", $side, $ns)
                [void]$border.SetAttribute("val", $ns, "single")
                [void]$border.SetAttribute("sz", $ns, "4")      # 0.5pt
                [void]$border.SetAttribute("space", $ns, "0")
                [void]$border.SetAttribute("color", $ns, "000000")  # 黒
                $tblBorders.AppendChild($border) | Out-Null
            }

            # OOXMLスキーマ順序に合わせてtblLayoutの前に挿入
            $tblLayout = $tblPr.SelectSingleNode("w:tblLayout", $nsm)
            if ($tblLayout) {
                $tblPr.InsertBefore($tblBorders, $tblLayout) | Out-Null
            } else {
                $tblPr.AppendChild($tblBorders) | Out-Null
            }
            $tableCount++

            # 行をページの境目で分けない（分けると、行の余白だけが次のページに空の行として残ることがある。Issue #2506）
            foreach ($tr in $tblPr.ParentNode.SelectNodes("w:tr", $nsm)) {
                $trPr = $tr.SelectSingleNode("w:trPr", $nsm)
                if (-not $trPr) {
                    $trPr = $xml.CreateElement("w", "trPr", $ns)
                    [void]$tr.PrependChild($trPr)
                }
                [void]$trPr.PrependChild($xml.CreateElement("w", "cantSplit", $ns))
            }
        }

        if ($tableCount -gt 0) {
            # 変更をZIPに書き戻す
            $entry.Delete()
            $newEntry = $archive.CreateEntry(
                "word/document.xml", [System.IO.Compression.CompressionLevel]::Optimal)
            $newStream = $newEntry.Open()
            $xml.Save($newStream)
            $newStream.Dispose()
        }

        return $tableCount
    }
    finally {
        $archive.Dispose()
    }
}

# スクリプトのディレクトリを取得
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

# マニュアル定義（対象一覧は manual-targets.ps1 に一元化。PDF 側と同じ一覧を使う。Issue #2241）
. (Join-Path $ScriptDir "manual-targets.ps1")
$Manuals = @(Get-ManualTargets)

# 対象マニュアルをフィルタ
if ($Target -ne "all") {
    $Manuals = $Manuals | Where-Object { $_.Key -eq $Target }
}

Write-Host "======================================" -ForegroundColor Cyan
Write-Host " マニュアル Word変換" -ForegroundColor Cyan
Write-Host "======================================" -ForegroundColor Cyan
Write-Host ""

# pandocの確認
Write-Host "[準備] pandocの確認..." -ForegroundColor Yellow
$PandocPath = Get-Command pandoc -ErrorAction SilentlyContinue

# PATHに無い場合、一般的なインストール場所を検索
if (-not $PandocPath) {
    $CommonPaths = @(
        "$env:LOCALAPPDATA\Pandoc\pandoc.exe",
        "$env:ProgramFiles\Pandoc\pandoc.exe",
        "${env:ProgramFiles(x86)}\Pandoc\pandoc.exe"
    )
    foreach ($Path in $CommonPaths) {
        if (Test-Path $Path) {
            $PandocPath = Get-Item $Path
            break
        }
    }
}

if (-not $PandocPath) {
    Write-Host "エラー: pandocが見つかりません。" -ForegroundColor Red
    Write-Host ""
    Write-Host "pandocをインストールしてください:" -ForegroundColor Yellow
    Write-Host "  方法1: winget install pandoc" -ForegroundColor White
    Write-Host "  方法2: https://pandoc.org/installing.html からダウンロード" -ForegroundColor White
    Write-Host ""
    exit 1
}

# パスの取得（Get-CommandとGet-Itemで異なるプロパティ名）
$PandocExe = if ($PandocPath.Source) { $PandocPath.Source } else { $PandocPath.FullName }
Write-Host "  pandoc: $PandocExe" -ForegroundColor Green

# リファレンスドキュメントの確認
$ReferenceDocPath = Join-Path $ScriptDir "reference.docx"
$ReferenceSummaryDocPath = Join-Path $ScriptDir "reference-summary.docx"
$UseReferenceDoc = Test-Path $ReferenceDocPath
if ($UseReferenceDoc) {
    Write-Host "  reference.docx: 使用する（横向き・ページ番号・余白を適用）" -ForegroundColor Green
} else {
    Write-Host "  警告: reference.docx が見つかりません。ページ番号・余白はデフォルトになります。" -ForegroundColor Yellow
    Write-Host "  作成: .\create-reference-doc.ps1 を実行してください。" -ForegroundColor Gray
}
if (Test-Path $ReferenceSummaryDocPath) {
    Write-Host "  reference-summary.docx: 使用する（概要版専用）" -ForegroundColor Green
} else {
    Write-Host "  警告: reference-summary.docx が見つかりません。概要版はデフォルトの reference.docx を使用します。" -ForegroundColor Yellow
}

# mermaid-filterの確認
$UseMermaidFilter = $false
if (-not $NoMermaid) {
    Write-Host "[準備] mermaid-filterの確認..." -ForegroundColor Yellow
    $MermaidFilterPath = Get-Command mermaid-filter.cmd -ErrorAction SilentlyContinue

    if ($MermaidFilterPath) {
        $UseMermaidFilter = $true
        Write-Host "  mermaid-filter: $($MermaidFilterPath.Source)" -ForegroundColor Green
    } else {
        Write-Host "  警告: mermaid-filterが見つかりません。Mermaid図はテキストのまま出力されます。" -ForegroundColor Yellow
        Write-Host "  インストール: npm install -g mermaid-filter" -ForegroundColor Gray
    }
} else {
    Write-Host "[準備] mermaid-filter: スキップ (-NoMermaid指定)" -ForegroundColor Gray
}
Write-Host ""

# 変換結果の追跡
$ConvertedCount = 0
$SkippedCount = 0
$ErrorCount = 0

# 各マニュアルを処理
foreach ($Manual in $Manuals) {
    $InputPath = Join-Path $ScriptDir $Manual.Markdown
    $OutputPath = Join-Path $ScriptDir $Manual.Docx

    Write-Host "--------------------------------------" -ForegroundColor Gray
    Write-Host "[$($Manual.Name)]" -ForegroundColor Cyan

    # 入力ファイルの確認
    if (-not (Test-Path $InputPath)) {
        Write-Host "  スキップ: 入力ファイルが見つかりません" -ForegroundColor Yellow
        Write-Host "    $InputPath" -ForegroundColor Gray
        $SkippedCount++
        continue
    }

    # 更新チェック（-Forceでない場合）
    if (-not $Force -and (Test-Path $OutputPath)) {
        $InputInfo = Get-Item $InputPath
        $OutputInfo = Get-Item $OutputPath

        if ($OutputInfo.LastWriteTime -ge $InputInfo.LastWriteTime) {
            Write-Host "  スキップ: 変更なし（.docxが最新）" -ForegroundColor Gray
            Write-Host "    .md:   $($InputInfo.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))" -ForegroundColor Gray
            Write-Host "    .docx: $($OutputInfo.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))" -ForegroundColor Gray
            $SkippedCount++
            continue
        }
    }

    # 変換実行
    if ($UseMermaidFilter) {
        Write-Host "  変換中（Mermaidフィルター有効）..." -ForegroundColor Yellow
    } else {
        Write-Host "  変換中..." -ForegroundColor Yellow
    }

    # Issue #454対応: --tocを削除（Markdownファイルに目次が既にあるため、重複を防ぐ）
    # --resource-path: 画像などのリソースをMarkdownファイルの場所から相対パスで解決
    $PandocArgs = @(
        $InputPath,
        "-o", $OutputPath,
        "--from", "markdown",
        "--to", "docx",
        "--resource-path", $ScriptDir,
        "--metadata", "title=$($Manual.Title)",
        "--metadata", "lang=ja-JP"
    )

    # リファレンスドキュメントの選択（マニュアルごとに異なるリファレンスを使用可能）
    $SelectedRefDoc = $null
    if ($Manual.ReferenceDoc) {
        $ManualRefPath = Join-Path $ScriptDir $Manual.ReferenceDoc
        if (Test-Path $ManualRefPath) {
            $SelectedRefDoc = $ManualRefPath
        } elseif ($UseReferenceDoc) {
            Write-Host "    警告: $($Manual.ReferenceDoc) が見つかりません。reference.docx を使用します。" -ForegroundColor Yellow
            $SelectedRefDoc = $ReferenceDocPath
        }
    } elseif ($UseReferenceDoc) {
        $SelectedRefDoc = $ReferenceDocPath
    }
    if ($SelectedRefDoc) {
        $PandocArgs += @("--reference-doc", $SelectedRefDoc)
    }

    # mermaid-filterが有効な場合、フィルターを追加
    if ($UseMermaidFilter) {
        $PandocArgs += @("-F", "mermaid-filter.cmd")
    }

    try {
        # バージョン注入: -Version 指定時かつ VersionTracked なマニュアルは
        # .mdの内容をメモリ上で置換し、stdinでpandocに渡す（元ファイルは変更しない）
        if ($Manual.VersionTracked -and -not [string]::IsNullOrEmpty($Version)) {
            $Content = Get-Content $InputPath -Raw -Encoding UTF8
            $Content = $Content -replace '(?m)^\*\*バージョン\*\*: [\d.]+', "**バージョン**: $Version"
            $PandocArgs[0] = "-"
            Write-Host "    バージョン注入: $Version" -ForegroundColor Gray
            # パイプの文字の符号化。Windows PowerShell 5.1 の既定は ASCII で日本語が ? になる。5.1 はグローバルの値だけを読むので、
            # このスクリプトの変数に代入しても、& で呼ばれたとき（build-installer.ps1）は効かない（Issue #2506）
            $PreviousEncoding = $global:OutputEncoding
            try {
                $global:OutputEncoding = New-Object System.Text.UTF8Encoding $false
                $Content | & $PandocExe $PandocArgs
            }
            finally {
                $global:OutputEncoding = $PreviousEncoding
            }
        } else {
            & $PandocExe $PandocArgs
        }
        if ($LASTEXITCODE -ne 0) {
            throw "pandocがエラーコード $LASTEXITCODE を返しました"
        }

        # Issue #2506: 定義の無い段落スタイルを補う（後処理）。欠けると PDF の表が崩れるので、失敗は変換の失敗として扱う
        $styleCount = Add-MissingParagraphStyles -DocxPath $OutputPath
        if ($styleCount -gt 0) {
            Write-Host "    段落スタイル: ${styleCount}個の定義を補完" -ForegroundColor Gray
        }

        # Issue #600: テーブルに罫線を追加（後処理）
        try {
            $borderCount = Add-TableBordersToDocx -DocxPath $OutputPath
            if ($borderCount -gt 0) {
                Write-Host "    テーブル罫線: ${borderCount}個のテーブルに適用" -ForegroundColor Gray
            }
        }
        catch {
            Write-Host "    警告: テーブル罫線の後処理をスキップしました: $($_.Exception.Message)" -ForegroundColor Yellow
        }

        # Issue #1489: テーブルセルの上下中央揃え（後処理）
        if ($Manual.TableCellVAlign) {
            try {
                $cellCount = Set-TableCellVerticalCenter -DocxPath $OutputPath
                if ($cellCount -gt 0) {
                    Write-Host "    テーブルセル上下中央: ${cellCount}個のセルに適用" -ForegroundColor Gray
                }
            }
            catch {
                Write-Host "    警告: テーブルセル上下中央の後処理をスキップしました: $($_.Exception.Message)" -ForegroundColor Yellow
            }
        }

        $FileInfo = Get-Item $OutputPath
        Write-Host "  完了: $($Manual.Docx)" -ForegroundColor Green
        Write-Host "    サイズ: $([math]::Round($FileInfo.Length / 1KB, 2)) KB" -ForegroundColor Gray
        $ConvertedCount++
    }
    catch {
        Write-Host "  エラー: 変換に失敗しました" -ForegroundColor Red
        Write-Host "    $($_.Exception.Message)" -ForegroundColor Red
        $ErrorCount++
    }
}

# 結果サマリ
Write-Host ""
Write-Host "======================================" -ForegroundColor Cyan
Write-Host " 完了!" -ForegroundColor Green
Write-Host "======================================" -ForegroundColor Cyan
Write-Host ""
Write-Host "  変換: $ConvertedCount 件" -ForegroundColor $(if ($ConvertedCount -gt 0) { "Green" } else { "Gray" })
Write-Host "  スキップ: $SkippedCount 件" -ForegroundColor Gray
if ($ErrorCount -gt 0) {
    Write-Host "  エラー: $ErrorCount 件" -ForegroundColor Red
}
Write-Host ""

# エラーがあった場合は終了コード1
if ($ErrorCount -gt 0) {
    exit 1
}

# 成功時も終了コードを明示する。exit を通らないと、& で呼んだ側の $LASTEXITCODE に直前のコマンドの値が残る
# （build-installer.ps1 で docx 変換が失敗した直後だと、PDF 変換が成功しても失敗と表示される。Issue #2241）
exit 0
