# インストーラーの作成に使う道具（Inno Setup・pandoc・LibreOffice）を、版を固定して導入する（Issue #2506）
# 使用方法: $tools = & tools/install-build-tools.ps1 -Directory <導入先>
#   戻り値: IsccPath / PandocDirectory / SofficePath
#
# release.yml がインストーラーを作る前に呼ぶ。ランナーに入っている版は予告なく変わり、ダウンロード元のファイルは差し替えられ得るため、
# URL の版と SHA-256 を下の表に固定し、一致しないファイルは実行も展開もしない。
#
# 版を上げるとき: 公式の配布元が示す値で確かめてから SHA-256 を書く（ダウンロードして計算しただけの値を「正しい値」にしない）。
#   Inno Setup・pandoc: GitHub の Release の digest（gh api repos/<所有者>/<リポジトリ>/releases/tags/<タグ>）
#   LibreOffice: URL は古い版も残る downloadarchive を使う。download.documentfoundation.org の同じ版とは別のファイルで、
#     .sha256 も無いので、<ファイル名>.asc を gpg --verify で検証してから（署名鍵 C2839ECAD9408FBE9531C3E9F434A1EFAFEEAEA3、
#     LibreOffice Build Team）、そのファイルの SHA-256 を書く
#
# 本ファイルは日本語を含むため BOM 付き UTF-8 で保存する（Windows PowerShell 5.1 でも読めるようにする）。

param(
    [string]$Directory = ""
)

$ErrorActionPreference = "Stop"

$BuildTools = @(
    @{
        Name = "Inno Setup"
        Version = "6.7.4"
        Url = "https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe"
        Sha256 = "a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c"
    },
    @{
        Name = "pandoc"
        Version = "3.15"
        Url = "https://github.com/jgm/pandoc/releases/download/3.15/pandoc-3.15-windows-x86_64.zip"
        Sha256 = "e2a4ef90759932b574f4e4afcf624b7f8b9b14cbba8744e86266a9096d351247"
    },
    @{
        Name = "LibreOffice"
        Version = "26.2.7.2"
        Url = "https://downloadarchive.documentfoundation.org/libreoffice/old/26.2.7.2/win/x86_64/LibreOffice_26.2.7.2_Win_x86-64.msi"
        Sha256 = "4dc72c6d99b2f7c28a320eb7995e5f2b400ac1468ea9ff6f52592c3ac093e647"
    }
)

. (Join-Path $PSScriptRoot "checksums.ps1")

# ファイルをダウンロードし、SHA-256 が一致したときだけパスを返す。一致しなければファイルを消して失敗する
function Get-VerifiedFile {
    param(
        [Parameter(Mandatory = $true)][string]$Url,
        [Parameter(Mandatory = $true)][string]$Sha256,
        [Parameter(Mandatory = $true)][string]$Directory,
        [int]$MaxAttempts = 3
    )
    $path = Join-Path $Directory ($Url.Substring($Url.LastIndexOf('/') + 1))
    for ($attempt = 1; ; $attempt++) {
        $client = New-Object System.Net.WebClient
        try {
            $client.DownloadFile($Url, $path)
            break
        } catch {
            if ($attempt -ge $MaxAttempts) { throw "ダウンロードできませんでした: $Url（$($_.Exception.Message)）" }
            Start-Sleep -Seconds (5 * $attempt)
        } finally {
            $client.Dispose()
        }
    }
    $actual = Get-Sha256Hex -Path $path
    if ($actual -ne $Sha256) {
        Remove-Item -LiteralPath $path -Force
        throw "SHA-256 が一致しないため使いません: $Url（期待: $Sha256 / 実際: $actual）"
    }
    return $path
}

function Invoke-Setup {
    param([string]$FilePath, [string[]]$Arguments)
    $process = Start-Process -FilePath $FilePath -ArgumentList $Arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "$FilePath が終了コード $($process.ExitCode) で失敗しました" }
}

# 関数だけを読み込むとき（テスト）は、導入先を渡さない
if ([string]::IsNullOrEmpty($Directory)) { return }

$null = New-Item -ItemType Directory -Force -Path $Directory
$Directory = (Resolve-Path -LiteralPath $Directory).ProviderPath
$files = @{}
foreach ($tool in $BuildTools) {
    Write-Host "  $($tool.Name) $($tool.Version) をダウンロード中..."
    $files[$tool.Name] = Get-VerifiedFile -Url $tool.Url -Sha256 $tool.Sha256 -Directory $Directory
}

$innoDirectory = Join-Path $Directory "inno"
Invoke-Setup $files["Inno Setup"] @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOICONS", "/CURRENTUSER", "/DIR=`"$innoDirectory`"")
Expand-Archive -LiteralPath $files["pandoc"] -DestinationPath (Join-Path $Directory "pandoc") -Force
# インストールはせず、ファイルだけを展開する（管理者インストール）
$officeDirectory = Join-Path $Directory "libreoffice"
Invoke-Setup "msiexec.exe" @("/a", "`"$($files["LibreOffice"])`"", "/qn", "TARGETDIR=`"$officeDirectory`"")

$find = {
    param($Root, $Name)
    $found = @(Get-ChildItem -LiteralPath $Root -Recurse -Filter $Name -File)
    if ($found.Count -ne 1) { throw "$Root に $Name が見つからないか、複数あります（$($found.Count) 件）" }
    $found[0].FullName
}
[PSCustomObject]@{
    IsccPath = & $find $innoDirectory "ISCC.exe"
    PandocDirectory = Split-Path -Parent (& $find (Join-Path $Directory "pandoc") "pandoc.exe")
    SofficePath = & $find $officeDirectory "soffice.com"
}
