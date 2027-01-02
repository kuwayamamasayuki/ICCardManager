#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace ICCardManager.Tests.Tools
{
    /// <summary>
    /// 配布するインストーラーを CI で作るためのスクリプト（<c>install-build-tools.ps1</c>・<c>build-installer.ps1</c>）の検査（Issue #2506）。
    /// </summary>
    /// <remarks>
    /// 導入する道具は、版と SHA-256 を固定し、一致しないファイルを使わない。マニュアルの変換に失敗したら止める
    /// （警告だけで続けていた頃は、以前の版のマニュアルが黙ってインストーラーに入っていた）。
    /// </remarks>
    [Trait("Category", "Unit")]
    public class InstallerBuildScriptTests : IDisposable
    {
        private static string ProjectDir => Path.Combine(PowerShellScriptRunner.RepositoryRoot, "ICCardManager");

        private static string ToolsScriptPath => Path.Combine(ProjectDir, "tools", "install-build-tools.ps1");

        private string SqliteInteropPath => Path.Combine(_tempDir, "publish", "x86", "SQLite.Interop.dll");

        private static string InstallerDir => Path.Combine(ProjectDir, "installer");

        private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "installer-build-" + Guid.NewGuid().ToString("N"));

        public InstallerBuildScriptTests()
        {
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }

        [Fact]
        public void 道具は版の入ったURLとSHA256で固定されていること()
        {
            var result = RunWithTools("ConvertTo-Json -Compress -InputObject @($BuildTools | ForEach-Object { [PSCustomObject]$_ })");

            result.ExitCode.Should().Be(0, result.StdErr);
            using var doc = JsonDocument.Parse(result.StdOut);
            var tools = doc.RootElement.EnumerateArray().ToList();
            tools.Select(t => t.GetProperty("Name").GetString()).Should().Equal("Inno Setup", "pandoc", "LibreOffice");
            foreach (var tool in tools)
            {
                var url = tool.GetProperty("Url").GetString()!;
                url.Should().StartWith("https://").And.Contain(tool.GetProperty("Version").GetString()!);
                url.Should().NotContain("latest");
                tool.GetProperty("Sha256").GetString().Should().MatchRegex("^[0-9a-f]{64}$");
            }
        }

        [Fact]
        public void ダウンロードしたファイルは_SHA256が一致したときだけ使う()
        {
            var source = Path.Combine(_tempDir, "tool.exe");
            File.WriteAllText(source, "tool");
            using var sha256 = SHA256.Create();
            var hash = string.Concat(sha256.ComputeHash(File.ReadAllBytes(source)).Select(b => b.ToString("x2")));
            var destination = Path.Combine(_tempDir, "destination");
            Directory.CreateDirectory(destination);
            var call = "Get-VerifiedFile -Url " + Q(new Uri(source).AbsoluteUri) + " -Directory " + Q(destination) + " -Sha256 ";

            var matched = RunWithTools(call + Q(hash));
            var mismatched = RunWithTools(call + Q(new string('0', 64)));

            matched.ExitCode.Should().Be(0, matched.StdErr);
            matched.StdOut.Trim().Should().Be(Path.Combine(destination, "tool.exe"));
            mismatched.ExitCode.Should().NotBe(0);
            mismatched.StdErr.Should().Contain("SHA-256 が一致しない");
            File.Exists(Path.Combine(destination, "tool.exe")).Should().BeFalse("一致しないファイルを残さない");
        }

        [Fact]
        public void 道具は照合を経てから実行_展開されること()
        {
            var text = Code(ToolsScriptPath);

            Regex.Matches(text, @"DownloadFile|Invoke-WebRequest|Invoke-RestMethod|Start-BitsTransfer|curl").Count
                .Should().Be(1, "ダウンロードは照合を行う Get-VerifiedFile の 1 か所だけ");
            text.Should().Contain("$files[$tool.Name] = Get-VerifiedFile -Url $tool.Url -Sha256 $tool.Sha256");
            text.Should().Contain("Invoke-Setup $files[\"Inno Setup\"]").And.Contain("-LiteralPath $files[\"pandoc\"]").And.Contain("$files[\"LibreOffice\"]");
        }

        [Theory]
        [InlineData("convert-to-docx.ps1", "docx 変換に失敗しました")]
        [InlineData("convert-to-pdf.ps1", "PDF 変換に失敗しました")]
        public void マニュアルの変換に失敗したら_インストーラーを作らずに止まる(string failing, string message)
        {
            var marker = PrepareInstallerFolder(failing);

            var result = RunBuildInstaller();

            result.ExitCode.Should().NotBe(0);
            (result.StdOut + result.StdErr).Should().Contain(message);
            File.Exists(marker).Should().BeFalse("古いマニュアルを同梱したインストーラーを作らない");
        }

        [Fact]
        public void 変換に成功すれば_渡した道具と版でインストーラーを作る()
        {
            var marker = PrepareInstallerFolder(failing: null);

            var result = RunBuildInstaller();

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            File.ReadAllText(marker).Should().Contain("/DMyAppVersion=9.8.7");
            File.ReadAllText(Path.Combine(_tempDir, "docs", "manual", "pdf-args.txt")).Should().Contain("True|soffice-path", "作り直しと LibreOffice の場所を渡す");
        }

        /// <summary>.docx はリポジトリに無いので、一度も変換していない環境では同梱できない。Inno Setup のエラーより先に理由を示す。</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SkipManualsは_以前に変換したdocxがそろっているときだけ使える(bool converted)
        {
            var marker = PrepareInstallerFolder("convert-to-docx.ps1");
            var manualDir = Path.Combine(_tempDir, "docs", "manual");
            File.Copy(Path.Combine(ProjectDir, "docs", "manual", "manual-targets.ps1"), Path.Combine(manualDir, "manual-targets.ps1"));
            foreach (var name in new[] { "はじめに", "ユーザーマニュアル", "ユーザーマニュアル概要版", "管理者マニュアル", "かんたん導入ガイド" }.Concat(converted ? new[] { "IT担当者ガイド" } : new string[0]))
            {
                File.WriteAllText(Path.Combine(manualDir, name + ".docx"), "docx");
            }

            var result = RunBuildInstaller(" -SkipManuals");

            File.Exists(marker).Should().Be(converted, result.StdOut + result.StdErr);
            if (!converted)
            {
                result.ExitCode.Should().NotBe(0);
                (result.StdOut + result.StdErr).Should().Contain("IT担当者ガイド.docx").And.NotContain("開発者ガイド.docx", "開発者ガイドは同梱しない");
            }
        }

        /// <summary>Issue #2530: SQLite のネイティブ DLL が無いと、インストール先でデータベースを開けない。</summary>
        [Fact]
        public void 発行した中にSQLiteのDLLが無ければ_インストーラーを作らずに止まる()
        {
            var marker = PrepareInstallerFolder(failing: null);
            File.Delete(SqliteInteropPath);

            var result = RunBuildInstaller();

            result.ExitCode.Should().NotBe(0);
            (result.StdOut + result.StdErr).Should().Contain("SQLite.Interop.dll");
            File.Exists(marker).Should().BeFalse();
        }

        [Fact]
        public void 本体の発行に_32bit用のSQLiteのDLLだけが含まれること()
        {
            // csproj を実際に評価し、dotnet publish がコピーするファイルの一覧を読む
            var project = Path.Combine(ProjectDir, "src", "ICCardManager", "ICCardManager.csproj");

            var result = PowerShellScriptRunner.RunCommand(
                "& dotnet msbuild " + Q(project) + " -p:Configuration=Release -t:ComputeResolvedFilesToPublishList -getItem:ResolvedFileToPublish\n" +
                "exit $LASTEXITCODE");

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            using var doc = JsonDocument.Parse(result.StdOut);
            var files = doc.RootElement.GetProperty("Items").GetProperty("ResolvedFileToPublish").EnumerateArray()
                .Where(f => f.GetProperty("Identity").GetString()!.EndsWith("SQLite.Interop.dll", StringComparison.OrdinalIgnoreCase))
                .ToList();
            files.Should().ContainSingle("本体は 32bit で動くので x64 用は要らない");
            files[0].GetProperty("RelativePath").GetString().Should().Be(@"x86\SQLite.Interop.dll");
            File.Exists(files[0].GetProperty("FullPath").GetString()).Should().BeTrue();
        }

        [Fact]
        public void 復元はロックファイルどおりに行うこと()
        {
            var text = Code(Path.Combine(InstallerDir, "build-installer.ps1"));

            Regex.Matches(text, @"dotnet restore[^\r\n]*").Cast<Match>().Select(m => m.Value)
                .Should().HaveCount(2).And.OnlyContain(c => c.Contains("--locked-mode"));
            Regex.Matches(text, @"dotnet publish[^\r\n]*").Cast<Match>().Select(m => m.Value)
                .Should().HaveCount(2).And.OnlyContain(c => c.Contains("--no-restore"), "publish の暗黙の復元はロックファイルを書き換え得る");
        }

        [Fact]
        public void バッチファイルはps1へ委譲し_ASCIIだけで書かれていること()
        {
            var bytes = File.ReadAllBytes(Path.Combine(InstallerDir, "build-installer.bat"));
            var text = Encoding.ASCII.GetString(bytes);

            bytes.Should().OnlyContain(b => b < 0x80, "cmd.exe はバッチファイル中の多バイト文字で読み取り位置がずれる");
            text.Should().Contain("-File \"%~dp0build-installer.ps1\" %*", "-SkipManuals などのオプションも渡す");
            text.Should().NotContain("dotnet").And.NotContain("ISCC").And.NotContain("pandoc", "手順を 2 か所に書くと片方だけ直される");
        }

        /// <summary>道具・変換スクリプトを代役にした <c>build-installer.ps1</c> の実行環境を作り、ISCC の代役が書く記録のパスを返す。</summary>
        private string PrepareInstallerFolder(string? failing)
        {
            var manualDir = Path.Combine(_tempDir, "docs", "manual");
            foreach (var folder in new[] { manualDir, Path.Combine(_tempDir, "installer"), Path.Combine(_tempDir, "tools"), Path.Combine(_tempDir, "publish") })
            {
                Directory.CreateDirectory(folder);
            }

            File.Copy(Path.Combine(InstallerDir, "build-installer.ps1"), Path.Combine(_tempDir, "installer", "build-installer.ps1"));
            File.Copy(Path.Combine(ProjectDir, "tools", "checksums.ps1"), Path.Combine(_tempDir, "tools", "checksums.ps1"));
            File.WriteAllText(Path.Combine(_tempDir, "publish", "ICCardManager.exe"), "exe");
            Directory.CreateDirectory(Path.GetDirectoryName(SqliteInteropPath)!);
            File.WriteAllText(SqliteInteropPath, "dll");
            File.WriteAllText(
                Path.Combine(manualDir, "convert-to-docx.ps1"),
                "param([switch]$NoMermaid, [switch]$Force, [string]$Version)\nexit " + (failing == "convert-to-docx.ps1" ? 1 : 0) + "\n");
            File.WriteAllText(
                Path.Combine(manualDir, "convert-to-pdf.ps1"),
                "param([switch]$Force, [string]$SofficePath)\nSet-Content pdf-args.txt \"$Force|$SofficePath\"\nexit " + (failing == "convert-to-pdf.ps1" ? 1 : 0) + "\n");

            var marker = Path.Combine(_tempDir, "iscc-args.txt");
            File.WriteAllText(
                Path.Combine(_tempDir, "iscc.cmd"),
                "@echo off\r\necho %* > \"" + marker + "\"\r\necho setup > \"" + Path.Combine(_tempDir, "installer", "output", "ICCardManager_Setup_9.8.7.exe") + "\"\r\n");
            return marker;
        }

        private ScriptResult RunBuildInstaller(string extraArguments = "") => PowerShellScriptRunner.RunCommand(
            "& " + Q(Path.Combine(_tempDir, "installer", "build-installer.ps1")) +
            " -SkipBuild -Version 9.8.7 -IsccPath " + Q(Path.Combine(_tempDir, "iscc.cmd")) + " -SofficePath 'soffice-path'" + extraArguments + "\n" +
            "exit $LASTEXITCODE");

        private static ScriptResult RunWithTools(string command) => PowerShellScriptRunner.RunCommand(
            "$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n. " + Q(ToolsScriptPath) + "\n" + command);

        private static string Code(string path) => Regex.Replace(File.ReadAllText(path, Encoding.UTF8), @"(?m)^\s*#.*$", string.Empty);

        private static string Q(string value) => PowerShellScriptRunner.SingleQuote(value);
    }
}
