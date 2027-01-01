# 配布物に含まれる部品の一覧（SBOM。CycloneDX 形式の JSON）を作り、実際に配布する DLL と突き合わせる（Issue #2507）
# 使用方法: tools/new-sbom.ps1 -Version 2.17.0 -OutputPath ICCardManager_2.17.0.cdx.json [-PublishDirectory publish]
#   先に dotnet restore と、publish フォルダー（DebugDataViewer の Tools を含む）の作成を済ませておく（release.yml が行う）
#
# 部品は、本体と DebugDataViewer の依存（NuGet の復元の結果）から CycloneDX のツールで書き出し、NuGet 管理外の felicalib.dll を足す。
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

# 配布するフォルダーの exe・dll と SBOM の食い違いを文章の配列で返す（空なら一致）
function Get-SbomProblems {
    param(
        [Parameter(Mandatory = $true)]$Sbom,
        [Parameter(Mandatory = $true)][string]$PublishDirectory,
        [Parameter(Mandatory = $true)][string]$PackagesDirectory
    )
    $problems = New-Object System.Collections.Generic.List[string]

    # 部品のファイル（小文字の名前と SHA-256）→ 部品の名前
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
                $providers[$key] += $component.name
            }
        } else {
            $providers["$($component.name.ToLowerInvariant()).dll|$($component.hashes[0].content)"] = @($component.name)
        }
    }

    $root = (Resolve-Path -LiteralPath $PublishDirectory).ProviderPath
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Extension -in @(".dll", ".exe") })
    foreach ($expected in $OwnFiles + "felicalib.dll") {
        if ($files.Name -notcontains $expected) { $problems.Add("${expected}: 配布するフォルダーにありません（$root）") }
    }
    $used = @{}
    foreach ($file in $files) {
        if ($OwnFiles -contains $file.Name) { continue }
        $key = "$($file.Name.ToLowerInvariant())|$(Get-Sha256Hex -Path $file.FullName)"
        if ($providers.ContainsKey($key)) {
            foreach ($name in $providers[$key]) { $used[$name] = $true }
        } else {
            $problems.Add("$($file.FullName.Substring($root.Length + 1)): SBOM のどの部品とも一致しません（一覧に無いか、版が違います）")
        }
    }
    foreach ($component in $Sbom.components) {
        if (-not $used.ContainsKey($component.name) -and $MetaPackages -notcontains $component.name) {
            $problems.Add("$($component.name) $($component.version): SBOM にありますが、DLL を配布していません")
        }
    }
    return , $problems.ToArray()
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

    $felicalib = New-FelicalibComponent -DllPath (Join-Path $projectRoot "src\ICCardManager\felicalib.dll")
    $sbom.components = @($sbom.components) + $felicalib
    ($sbom.dependencies | Where-Object { $_.ref -eq $sbom.metadata.component.'bom-ref' }).dependsOn += $felicalib.'bom-ref'
    $sbom.dependencies = @($sbom.dependencies) + [PSCustomObject]@{ ref = $felicalib.'bom-ref'; dependsOn = @() }

    $assets = [System.IO.File]::ReadAllText((Join-Path $projectRoot "src\ICCardManager\obj\project.assets.json")) | ConvertFrom-Json
    $packagesDirectory = @($assets.packageFolders.PSObject.Properties.Name)[0]
    $problems = Get-SbomProblems -Sbom $sbom -PublishDirectory $PublishDirectory -PackagesDirectory $packagesDirectory
    if ($problems.Count -gt 0) {
        throw "SBOM が配布する DLL と一致しません:`n" + (($problems | ForEach-Object { "  - $_" }) -join "`n")
    }

    $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
    [System.IO.File]::WriteAllText($output, ($sbom | ConvertTo-Json -Depth 100) + "`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "SBOM を作成しました: $output（部品 $($sbom.components.Count) 件、配布する DLL とすべて一致）"
} finally {
    Remove-Item -LiteralPath $workDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
