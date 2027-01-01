# 配布物に含まれる部品の一覧（SBOM。CycloneDX 形式の JSON）を作り、実際に配布する DLL と突き合わせる（Issue #2507）
# 使用方法: tools/new-sbom.ps1 -Version 2.17.0 -OutputPath ICCardManager_2.17.0.cdx.json [-PublishDirectory publish]
#   先に dotnet restore と、publish フォルダー（DebugDataViewer の Tools を含む）の作成を済ませておく（release.yml が行う）
#
# 部品は、本体と DebugDataViewer の依存（NuGet の復元の結果）から CycloneDX のツールで書き出し、NuGet 管理外の felicalib.dll と、
# SQLite.Interop.dll に埋め込まれた SQLite 本体（脆弱性は NuGet パッケージではなく本体の版で公表される）を足す。
# 突き合わせは名前ではなく中身で行う。配布する DLL は、一覧にある部品のその版の NuGet パッケージにあるファイルと一致しなければならない。
# 一覧に無い DLL・版の違う DLL・DLL を配布していない部品があれば失敗する（誤った一覧を公開しない）。
#
# CycloneDX のツールの版を上げるとき: GitHub の Release の digest（gh api repos/CycloneDX/cyclonedx-dotnet/releases/latest）を書き写す。
#
# 本ファイルは日本語を含むため BOM 付き UTF-8 で保存する（Windows PowerShell 5.1 でも読めるようにする）。

param(
    [string]$Version = "",
    [string]$OutputPath = "",
    [string]$PublishDirectory = "publish"
)

$ErrorActionPreference = "Stop"

$CycloneDxTool = @{
    Version = "6.3.2"
    Url = "https://github.com/CycloneDX/cyclonedx-dotnet/releases/download/v6.3.2/CycloneDX.6.3.2.nupkg"
    Sha256 = "7f48405e595fe4eb796d2953835774a8bdaecd7418049bd5da071b85bf328671"
}

# ビルドのときだけ使い、配布物に入らないパッケージ（名前の先頭）
$BuildOnlyPackages = @("Microsoft.NETFramework.ReferenceAssemblies")
# それ自体は DLL を持たず、ほかのパッケージを束ねるだけのパッケージ。脆弱性はこの名前で公表され得るので、一覧には残す
$MetaPackages = @("System.Data.SQLite.Core")
# SQLite 本体の部品の名前。SQLite.Interop.dll の中にあるので、DLL としてはパッケージ（Stub.System.Data.SQLite.…）と突き合わせる
$SqliteName = "SQLite"
# 自分たちで作る実行ファイル
$OwnFiles = @("ICCardManager.exe", "DebugDataViewer.exe")

. (Join-Path $PSScriptRoot "install-build-tools.ps1")

# 複数の SBOM（ConvertFrom-Json の結果）を、最初のものにまとめる。同じ部品（purl が同じ）は 1 つにする
function Merge-Sbom {
    param([Parameter(Mandatory = $true)][object[]]$Sboms)
    $result = $Sboms[0]
    $components = [ordered]@{}
    $dependencies = [ordered]@{}
    foreach ($sbom in $Sboms) {
        foreach ($component in @($sbom.components)) {
            if (@($BuildOnlyPackages | Where-Object { $component.name.StartsWith($_) }).Count -gt 0) { continue }
            $components[$component.purl] = $component
        }
    }
    $root = $result.metadata.component.'bom-ref'
    foreach ($sbom in $Sboms) {
        foreach ($dependency in @($sbom.dependencies)) {
            # 2 つ目以降の製品そのもの（DebugDataViewer）の行は、部品として載せないので省く
            if ($dependency.ref -ne $root -and -not $components.Contains($dependency.ref)) { continue }
            $dependsOn = @(@($dependency.dependsOn) | Where-Object { $_ -and $components.Contains($_) })
            if ($dependencies.Contains($dependency.ref)) { $dependsOn = @(@($dependencies[$dependency.ref].dependsOn) + $dependsOn | Select-Object -Unique) }
            $dependencies[$dependency.ref] = [PSCustomObject]@{ ref = $dependency.ref; dependsOn = $dependsOn }
        }
    }
    $result.components = @($components.Values)
    $result.dependencies = @($dependencies.Values)
    return $result
}

# NuGet 管理外のネイティブ DLL（tmurakam/felicalib）の部品。版は DLL のファイルバージョン、SHA-256 は実物から取る
function New-FelicalibComponent {
    param([Parameter(Mandatory = $true)][string]$DllPath)
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path -LiteralPath $DllPath).ProviderPath)
    $version = "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)"
    return [PSCustomObject]@{
        type = "library"
        'bom-ref' = "pkg:github/tmurakam/felicalib@$version"
        name = "felicalib"
        version = $version
        description = "FeliCa (Sony PaSoRi) access library. Native x86 DLL (felicalib.dll) not managed by NuGet."
        scope = "required"
        hashes = @([PSCustomObject]@{ alg = "SHA-256"; content = (Get-Sha256Hex -Path $DllPath) })
        licenses = @([PSCustomObject]@{ license = [PSCustomObject]@{ id = "BSD-3-Clause" } })
        purl = "pkg:github/tmurakam/felicalib@$version"
        externalReferences = @([PSCustomObject]@{ url = "https://github.com/tmurakam/felicalib"; type = "vcs" })
    }
}

# SQLite.Interop.dll に埋め込まれた SQLite 本体の部品。版は、配布する DLL の中の文字列（sqlite3_version）から読む
function New-SqliteComponent {
    param([Parameter(Mandatory = $true)][string]$PublishDirectory)
    $dlls = @(Get-ChildItem -LiteralPath $PublishDirectory -Recurse -File -Filter "SQLite.Interop.dll")
    if ($dlls.Count -eq 0) { throw "SQLite.Interop.dll が配布するフォルダーにありません（$PublishDirectory）" }
    $versions = @(foreach ($dll in $dlls) {
        $text = [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($dll.FullName))
        $found = @([regex]::Matches($text, "(?<![\d.])(3\.\d+\.\d+)\x00") | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
        if ($found.Count -ne 1) { throw "SQLite の版を $($dll.FullName) から読み取れません（候補 $($found.Count) 件）" }
        $found[0]
    }) | Select-Object -Unique
    if (@($versions).Count -ne 1) { throw "配布する SQLite.Interop.dll の SQLite の版がそろっていません: $($versions -join ', ')" }
    $version = @($versions)[0]
    return [PSCustomObject]@{
        type = "library"
        'bom-ref' = "pkg:generic/sqlite@$version"
        name = $SqliteName
        version = $version
        description = "SQLite library embedded in SQLite.Interop.dll (System.Data.SQLite)."
        scope = "required"
        licenses = @([PSCustomObject]@{ license = [PSCustomObject]@{ id = "blessing" } })
        cpe = "cpe:2.3:a:sqlite:sqlite:${version}:*:*:*:*:*:*:*"
        purl = "pkg:generic/sqlite@$version"
        externalReferences = @([PSCustomObject]@{ url = "https://www.sqlite.org/"; type = "website" })
    }
}

# NuGet のツールが書き出さない部品を、依存元（bom-ref）の依存として足す
function Add-SbomComponent {
    param(
        [Parameter(Mandatory = $true)]$Sbom,
        [Parameter(Mandatory = $true)]$Component,
        [Parameter(Mandatory = $true)][string]$Parent
    )
    $parentRow = @($Sbom.dependencies | Where-Object { $_.ref -eq $Parent })
    if ($parentRow.Count -ne 1) { throw "$($Component.name) の依存元が SBOM にありません: $Parent" }
    $Sbom.components = @($Sbom.components) + $Component
    $parentRow[0].dependsOn = @($parentRow[0].dependsOn) + $Component.'bom-ref'
    $Sbom.dependencies = @($Sbom.dependencies) + [PSCustomObject]@{ ref = $Component.'bom-ref'; dependsOn = @() }
}

# 配布するフォルダーの exe・dll と SBOM の食い違いを文章の配列で返す（空なら一致）
function Get-SbomProblems {
    param(
        [Parameter(Mandatory = $true)]$Sbom,
        [Parameter(Mandatory = $true)][string]$PublishDirectory,
        [Parameter(Mandatory = $true)][string]$PackagesDirectory
    )
    $problems = New-Object System.Collections.Generic.List[string]

    # 部品のファイル（小文字の名前と SHA-256）→ 部品の purl（名前だけにすると、配布していない版が混ざっても気付けない）
    $providers = @{}
    foreach ($component in $Sbom.components) {
        if ("$($component.purl)".StartsWith("pkg:nuget/")) {
            $package = Join-Path (Join-Path $PackagesDirectory $component.name.ToLowerInvariant()) $component.version.ToLowerInvariant()
            if (-not (Test-Path -LiteralPath $package)) {
                $problems.Add("$($component.name) $($component.version): NuGet パッケージが見つかりません（$package）")
                continue
            }
            foreach ($file in @(Get-ChildItem -LiteralPath $package -Recurse -File | Where-Object { $_.Extension -eq ".dll" })) {
                $key = "$($file.Name.ToLowerInvariant())|$(Get-Sha256Hex -Path $file.FullName)"
                if (-not $providers.ContainsKey($key)) { $providers[$key] = @() }
                $providers[$key] += $component.purl
            }
        } elseif ($component.name -ne $SqliteName) {
            $providers["$($component.name.ToLowerInvariant()).dll|$($component.hashes[0].content)"] = @($component.purl)
        }
    }

    $root = (Resolve-Path -LiteralPath $PublishDirectory).ProviderPath
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Extension -in @(".dll", ".exe") })
    foreach ($expected in $OwnFiles + "felicalib.dll") {
        if ($files.Name -notcontains $expected) { $problems.Add("${expected}: 配布するフォルダーにありません（$root）") }
    }
    # SQLite 本体は DLL のファイルとしては突き合わせられないので、載っていることだけを確かめる
    if (@($Sbom.components | Where-Object { $_.name -eq $SqliteName }).Count -ne 1) { $problems.Add("${SqliteName}: SQLite 本体の部品が SBOM にありません") }
    $used = @{}
    foreach ($file in $files) {
        if ($OwnFiles -contains $file.Name) { continue }
        $key = "$($file.Name.ToLowerInvariant())|$(Get-Sha256Hex -Path $file.FullName)"
        if ($providers.ContainsKey($key)) {
            foreach ($purl in $providers[$key]) { $used[$purl] = $true }
        } else {
            $problems.Add("$($file.FullName.Substring($root.Length + 1)): SBOM のどの部品とも一致しません（一覧に無いか、版が違います）")
        }
    }
    foreach ($component in $Sbom.components) {
        if (-not $used.ContainsKey($component.purl) -and $MetaPackages -notcontains $component.name -and $component.name -ne $SqliteName) {
            $problems.Add("$($component.name) $($component.version): SBOM にありますが、DLL を配布していません")
        }
    }
    return , $problems.ToArray()
}

# 食い違いがあれば失敗する（誤った一覧を公開しない）
function Assert-SbomMatchesPublish {
    param(
        [Parameter(Mandatory = $true)]$Sbom,
        [Parameter(Mandatory = $true)][string]$PublishDirectory,
        [Parameter(Mandatory = $true)][string]$PackagesDirectory
    )
    $problems = Get-SbomProblems -Sbom $Sbom -PublishDirectory $PublishDirectory -PackagesDirectory $PackagesDirectory
    if ($problems.Count -gt 0) {
        throw "SBOM が配布する DLL と一致しません:`n" + (($problems | ForEach-Object { "  - $_" }) -join "`n")
    }
}

# 関数だけを読み込むとき（テスト）は、出力先を渡さない
if ([string]::IsNullOrEmpty($OutputPath)) { return }
if ([string]::IsNullOrEmpty($Version)) { throw "-Version を指定してください" }

$projectRoot = Split-Path -Parent $PSScriptRoot
$workDirectory = Join-Path ([System.IO.Path]::GetTempPath()) "sbom-$([guid]::NewGuid().ToString('N'))"
$null = New-Item -ItemType Directory -Path $workDirectory
try {
    $package = Get-VerifiedFile -Url $CycloneDxTool.Url -Sha256 $CycloneDxTool.Sha256 -Directory $workDirectory
    # 取得元を、照合したファイルのあるフォルダーだけにする（nuget.org の同じ版を拾わない）
    $config = Join-Path $workDirectory "nuget.config"
    [System.IO.File]::WriteAllText($config, "<configuration><packageSources><clear /><add key=`"verified`" value=`"$workDirectory`" /></packageSources></configuration>")
    $toolDirectory = Join-Path $workDirectory "tool"
    dotnet tool install CycloneDX --version $CycloneDxTool.Version --tool-path $toolDirectory --configfile $config | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "CycloneDX のツールを導入できませんでした: $package" }

    $sboms = @(foreach ($project in "src\ICCardManager\ICCardManager.csproj", "tools\DebugDataViewer\DebugDataViewer.csproj") {
        $name = "$([System.IO.Path]::GetFileNameWithoutExtension($project)).json"
        & (Join-Path $toolDirectory "dotnet-CycloneDX.exe") (Join-Path $projectRoot $project) `
            --output $workDirectory --filename $name --output-format Json --spec-version 1.6 `
            --exclude-dev --disable-package-restore --set-name ICCardManager --set-version $Version | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "SBOM を書き出せませんでした: $project" }
        [System.IO.File]::ReadAllText((Join-Path $workDirectory $name)) | ConvertFrom-Json
    })
    $sbom = Merge-Sbom -Sboms $sboms

    Add-SbomComponent -Sbom $sbom -Parent $sbom.metadata.component.'bom-ref' `
        -Component (New-FelicalibComponent -DllPath (Join-Path $projectRoot "src\ICCardManager\felicalib.dll"))
    $sqliteParent = @($sbom.components | Where-Object { $_.name -eq "Stub.System.Data.SQLite.Core.NetFramework" })[0].'bom-ref'
    Add-SbomComponent -Sbom $sbom -Parent $sqliteParent -Component (New-SqliteComponent -PublishDirectory $PublishDirectory)

    $assets = [System.IO.File]::ReadAllText((Join-Path $projectRoot "src\ICCardManager\obj\project.assets.json")) | ConvertFrom-Json
    $packagesDirectory = @($assets.packageFolders.PSObject.Properties.Name)[0]
    Assert-SbomMatchesPublish -Sbom $sbom -PublishDirectory $PublishDirectory -PackagesDirectory $packagesDirectory

    $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
    [System.IO.File]::WriteAllText($output, ($sbom | ConvertTo-Json -Depth 100) + "`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "SBOM を作成しました: $output（部品 $($sbom.components.Count) 件、配布する DLL とすべて一致）"
} finally {
    Remove-Item -LiteralPath $workDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
