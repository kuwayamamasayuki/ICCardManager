#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using Xunit;

namespace ICCardManager.Tests.Tools
{
    /// <summary>
    /// <c>tools/publish-release.ps1</c> を、偽の <c>gh</c>・<c>git</c> で最初から最後まで実行する検査（Issue #2505）。
    /// </summary>
    /// <remarks>
    /// 公開した Release は成果物もタグも変更できない（immutable releases）ため、そろっていない・食い違った状態で
    /// 公開しないことと、公開済みの版に何もしないことを、書き込みの操作の記録で確かめる。
    /// 偽の <c>gh</c> は受け取った引数を空白でつないで照合する。知らない引数は失敗にする（引数の渡し方の誤りを見逃さない）。
    /// </remarks>
    [Trait("Category", "Unit")]
    public class PublishReleaseScriptTests : IDisposable
    {
        private const string Version = "9.8.7";

        private static string ToolsDir => Path.Combine(PowerShellScriptRunner.RepositoryRoot, "ICCardManager", "tools");

        private readonly string _root = Path.Combine(Path.GetTempPath(), "publish-release-" + Guid.NewGuid().ToString("N"));

        private string LogPath => Path.Combine(_root, "calls.log");

        public PublishReleaseScriptTests()
        {
            foreach (var folder in new[] { "tools", @"src\ICCardManager", @"installer\output", "assets" })
            {
                Directory.CreateDirectory(Path.Combine(_root, folder));
            }

            foreach (var name in new[] { "publish-release.ps1", "release-notes.ps1", "checksums.ps1" })
            {
                // Windows PowerShell 5.1 で実行するため、BOM を付けて写す（publish-release.ps1 は pwsh 用で BOM が無い）
                File.WriteAllText(Path.Combine(_root, "tools", name), File.ReadAllText(Path.Combine(ToolsDir, name), Encoding.UTF8), new UTF8Encoding(true));
            }

            File.WriteAllText(
                Path.Combine(_root, @"src\ICCardManager\ICCardManager.csproj"),
                $"<Project><PropertyGroup><Version>{Version}</Version></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(_root, "CHANGELOG.md"), $"# 更新履歴\n\n### v{Version} (2027-01-01)\n\n- 変更\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(_root, $@"installer\output\ICCardManager_Setup_{Version}.exe"), "installer");
            // release.yml が下書きに添付した状態
            File.WriteAllText(Path.Combine(_root, "assets", $"ICCardManager-v{Version}.zip"), "zip");
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* ignore */ }
        }

        [Fact]
        public void 下書きにそろえて照合してから最後に公開する()
        {
            var result = Run();

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            Mutations().Should().Equal(
                $"release upload v{Version}",
                $"release edit v{Version} --notes-file",
                $"release edit v{Version} --draft=false");
            result.StdOut.Should().Contain("以後、成果物とタグは変更できません");

            File.ReadAllLines(Path.Combine(_root, "assets", "SHA256SUMS.txt")).Should().HaveCount(2, "ZIP とインストーラーの 2 行");
        }

        [Fact]
        public void まだReleaseが無ければタグを打ってから進み最後に公開する()
        {
            var result = Run("$global:ReleaseMissingAtFirst = $true", arguments: "-SkipBuild");

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            Calls().Should().Contain(c => c.EndsWith($"push origin v{Version}"));
            Mutations().Last().Should().Be($"release edit v{Version} --draft=false");
        }

        [Fact]
        public void 変更できない状態にならなければ公開の後に警告する()
        {
            var result = Run("$global:Immutable = $false");

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            result.StdOut.Should().Contain("Enable release immutability");
        }

        [Theory]
        [InlineData("$global:CorruptDigestOf = 'ICCardManager-v9.8.7.zip'", "ICCardManager-v9.8.7.zip: SHA-256 が一致しません")]
        [InlineData("$global:CorruptDigestOf = 'ICCardManager_Setup_9.8.7.exe'", "ICCardManager_Setup_9.8.7.exe: SHA-256 が一致しません")]
        [InlineData("$global:CorruptDigestOf = 'SHA256SUMS.txt'", "SHA256SUMS.txt: SHA-256 が一致しません")]
        [InlineData("$global:HiddenAsset = 'ICCardManager_Setup_9.8.7.exe'", "ICCardManager_Setup_9.8.7.exe: 添付されていません")]
        [InlineData("[System.IO.File]::WriteAllText((Join-Path $Assets 'extra.txt'), 'x')", "extra.txt: チェックサムに載っていないファイルが添付されています")]
        [InlineData("$global:ApiFails = $true", "Release の情報を読めませんでした")]
        public void 添付ファイルがチェックサムと一致しなければ公開しない(string setup, string message)
        {
            var result = Run(setup);

            result.ExitCode.Should().Be(1);
            result.StdOut.Should().Contain(message).And.Contain("-SkipTag -SkipBuild");
            Mutations().Should().NotContain(m => m.Contains("--draft=false"));
        }

        [Fact]
        public void 本文が正しく設定されなければ公開しない()
        {
            var result = Run("$global:DropBody = $true");

            result.ExitCode.Should().Be(1);
            Mutations().Should().NotContain(m => m.Contains("--draft=false"));
        }

        [Fact]
        public void 公開したことを読み戻せなければ失敗とする()
        {
            var result = Run("$global:PublishIgnored = $true");

            result.ExitCode.Should().Be(1);
            result.StdOut.Should().Contain("公開されたことを確かめられませんでした").And.NotContain("リリース完了");
        }

        [Fact]
        public void 公開済みの版には何もせず版を上げるよう案内する()
        {
            var result = Run("$global:Draft = $false", arguments: string.Empty);

            result.ExitCode.Should().Be(1);
            result.StdOut.Should().Contain("既に公開されています").And.Contain("バージョンを上げて");
            Mutations().Should().BeEmpty();
            Calls().Should().NotContain(c => c.StartsWith("git tag") || c.Contains(" tag v"), "タグを打つ前に止まる");
        }

        [Fact]
        public void 待っている間に公開済みになっていたら止まる()
        {
            var result = Run("$global:PublishedWhileWaiting = $true");

            result.ExitCode.Should().Be(1);
            result.StdOut.Should().Contain("既に公開されています");
            Mutations().Should().BeEmpty();
        }

        private string[] Calls() => File.Exists(LogPath) ? File.ReadAllLines(LogPath, Encoding.UTF8) : Array.Empty<string>();

        /// <summary>GitHub を書き換える操作の記録（順序どおり。ファイルのパスは落とす）。</summary>
        private string[] Mutations() => Calls()
            .Where(c => c.StartsWith("gh release upload") || c.StartsWith("gh release edit") || c.StartsWith("gh release create") || c.StartsWith("gh release delete"))
            .Select(c => c.Substring("gh ".Length))
            .Select(c => c.StartsWith("release upload") ? string.Join(" ", c.Split(' ').Take(3)) : c)
            .Select(c => c.Contains("--notes-file") ? c.Substring(0, c.IndexOf("--notes-file", StringComparison.Ordinal) + "--notes-file".Length) : c)
            .ToArray();

        private ScriptResult Run(string setup = "", string arguments = "-SkipTag -SkipBuild") =>
            PowerShellScriptRunner.RunCommand(
                "$ErrorActionPreference = 'Stop'\n" +
                "$ProgressPreference = 'SilentlyContinue'\n" +
                "$Root = " + PowerShellScriptRunner.SingleQuote(_root) + "\n" +
                FakeCommands + "\n" + setup + "\n" +
                "& (Join-Path $Root 'tools\\publish-release.ps1') -Version " + Version + " -Force -ReleaseWaitSeconds 0 " + arguments + "\n" +
                "exit $LASTEXITCODE\n");

        private const string FakeCommands = @"
$Assets = Join-Path $Root 'assets'
$Log = Join-Path $Root 'calls.log'
$Tag = 'v9.8.7'
. (Join-Path $Root 'tools\checksums.ps1')
Write-Sha256SumsFile -Path (Join-Path $Assets 'SHA256SUMS.txt') -Lines @(Get-Sha256SumLine -Path (Join-Path $Assets ""ICCardManager-$Tag.zip""))
$global:Draft = $true; $global:Immutable = $true; $global:CorruptDigestOf = ''; $global:HiddenAsset = ''
$global:ApiFails = $false; $global:DropBody = $false; $global:PublishIgnored = $false; $global:PublishedWhileWaiting = $false
$global:Body = ''; $global:ReleaseMissingAtFirst = $false

function Write-Call([string]$Text) { [System.IO.File]::AppendAllText($Log, ""$Text`n"", (New-Object System.Text.UTF8Encoding($false))) }

function git {
    $line = $args -join ' '
    Write-Call ""git $line""
    $global:LASTEXITCODE = 0
    if ($line -like '*rev-parse --abbrev-ref HEAD') { return 'main' }
}

function gh {
    $line = $args -join ' '
    Write-Call ""gh $line""
    $global:LASTEXITCODE = 0
    $json = { param($Value) ConvertTo-Json $Value -Depth 5 -Compress }
    if ($line -eq ""release view $Tag --json isDraft"") {
        if ($global:ReleaseMissingAtFirst) { $global:LASTEXITCODE = 1; return }
        return (& $json @{ isDraft = $global:Draft })
    }
    if ($line -eq ""release view $Tag --json assets,isDraft"") {
        return (& $json @{ isDraft = ($global:Draft -and -not $global:PublishedWhileWaiting); assets = @(@{ name = 'SHA256SUMS.txt'; state = 'uploaded' }) })
    }
    if ($line -eq ""release view $Tag --json body"") { return (& $json @{ body = $global:Body }) }
    if ($line -eq ""release view $Tag --json uploadUrl -q .uploadUrl"") { return 'https://uploads.example.invalid/repos/owner/repo/releases/123/assets{?name,label}' }
    if ($line -eq 'repo view --json url -q .url') { return 'https://example.invalid/owner/repo' }
    if ($line -like ""release download $Tag --pattern SHA256SUMS.txt --dir * --clobber"") {
        Copy-Item (Join-Path $Assets 'SHA256SUMS.txt') $args[6]; return
    }
    if ($args[0] -eq 'release' -and $args[1] -eq 'upload' -and $args[2] -eq $Tag -and $args.Count -eq 6 -and $args[5] -eq '--clobber') {
        Copy-Item $args[3], $args[4] $Assets -Force; return
    }
    if ($args[1] -eq 'edit' -and $args[3] -eq '--notes-file' -and $args.Count -eq 5) {
        if (-not $global:DropBody) { $global:Body = [System.IO.File]::ReadAllText($args[4]) }
        return
    }
    if ($line -eq ""release edit $Tag --draft=false"") { if (-not $global:PublishIgnored) { $global:Draft = $false }; return }
    if ($line -eq 'api repos/owner/repo/releases/123') {
        if ($global:ApiFails) { $global:LASTEXITCODE = 1; return }
        $list = @(Get-ChildItem $Assets | Where-Object { $_.Name -ne $global:HiddenAsset } | ForEach-Object {
            $digest = 'sha256:' + (Get-Sha256Hex -Path $_.FullName)
            if ($_.Name -eq $global:CorruptDigestOf) { $digest = 'sha256:' + ('0' * 64) }
            @{ name = $_.Name; state = 'uploaded'; digest = $digest }
        })
        return (& $json @{ draft = $global:Draft; immutable = ($global:Immutable -and -not $global:Draft); assets = $list })
    }
    Write-Call ""UNKNOWN $line""
    $global:LASTEXITCODE = 1
}
";
    }
}
