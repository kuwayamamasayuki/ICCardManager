#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using ICCardManager.Infrastructure.Security;
using Xunit;

namespace ICCardManager.Tests.Tools
{
    /// <summary>
    /// 配布物の部品の一覧（SBOM）を作る <c>tools/new-sbom.ps1</c> の検査（Issue #2507）。
    /// </summary>
    /// <remarks>
    /// 誤った一覧は、脆弱性が公表されたときに「影響なし」と誤って判断させる。配布する DLL と中身で突き合わせ、
    /// 食い違えば公開しないことを確かめる。CycloneDX のツールを使う通しの実行は release.yml の試走で確かめる。
    /// </remarks>
    [Trait("Category", "Unit")]
    public class SbomScriptTests : IDisposable
    {
        private static string ProjectDir => Path.Combine(PowerShellScriptRunner.RepositoryRoot, "ICCardManager");

        private readonly string _root = Path.Combine(Path.GetTempPath(), "sbom-tests-" + Guid.NewGuid().ToString("N"));

        private const string SqliteComponentJson = "{\"name\":\"SQLite\",\"version\":\"3.46.1\",\"purl\":\"pkg:generic/sqlite@3.46.1\"}";

        private string Publish => Path.Combine(_root, "publish");

        private string Packages => Path.Combine(_root, "packages");

        public SbomScriptTests()
        {
            // 配布するフォルダー: 本体と Tools（DebugDataViewer）に、部品 Lib.A・Lib.B と felicalib.dll
            Write(Path.Combine(Publish, "ICCardManager.exe"), "app");
            Write(Path.Combine(Publish, "Lib.A.dll"), "a-1.0.0");
            Write(Path.Combine(Publish, "felicalib.dll"), "abc");
            Write(Path.Combine(Publish, "Tools", "DebugDataViewer.exe"), "viewer");
            Write(Path.Combine(Publish, "Tools", "B.Native.dll"), "b-2.0.0");
            Write(Path.Combine(Publish, "appsettings.json"), "{}");
            // NuGet のキャッシュ（フォルダー名は小文字）
            Write(Path.Combine(Packages, "lib.a", "1.0.0", "lib", "net48", "Lib.A.dll"), "a-1.0.0");
            Write(Path.Combine(Packages, "lib.a", "1.1.0", "lib", "net48", "Lib.A.dll"), "a-1.1.0");
            Write(Path.Combine(Packages, "lib.b", "2.0.0", "runtimes", "win", "B.Native.dll"), "b-2.0.0");
            Write(Path.Combine(Packages, "system.data.sqlite.core", "1.0.119", "meta.nuspec"), "x");
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* ignore */ }
        }

        [Fact]
        public void 突き合わせ_配布するDLLと部品が過不足なく一致すれば問題なしとする()
            => Problems().Should().BeEmpty("DLL を持たない束ね役のパッケージ（System.Data.SQLite.Core）は一覧に残してよい");

        [Fact]
        public void 突き合わせ_一覧に無いDLLを検出する()
        {
            Write(Path.Combine(Publish, "Tools", "Unknown.dll"), "x");

            Problems().Should().ContainSingle().Which.Should().StartWith(@"Tools\Unknown.dll: SBOM のどの部品とも一致しません");
        }

        [Fact]
        public void 突き合わせ_名前が同じでも版の違うDLLを検出する()
        {
            Write(Path.Combine(Publish, "Lib.A.dll"), "a-1.1.0");

            Problems().Should().Equal(
                "Lib.A.dll: SBOM のどの部品とも一致しません（一覧に無いか、版が違います）",
                "Lib.A 1.0.0: SBOM にありますが、DLL を配布していません");
        }

        [Fact]
        public void 突き合わせ_差し替えられたfelicalibを検出する()
        {
            Write(Path.Combine(Publish, "felicalib.dll"), "xyz");

            Problems().Should().Contain(p => p.StartsWith("felicalib.dll: SBOM のどの部品とも一致しません"));
        }

        [Fact]
        public void 突き合わせ_SQLite本体の部品が抜けていれば検出する()
            => Problems(s => s.Replace("," + SqliteComponentJson, string.Empty))
                .Should().Equal("SQLite: SQLite 本体の部品が SBOM にありません");

        [Fact]
        public void 突き合わせ_配布していない版が混ざっていれば検出する()
            => Problems(s => s.Replace("{\"components\":[", "{\"components\":[{\"name\":\"Lib.A\",\"version\":\"1.1.0\",\"purl\":\"pkg:nuget/Lib.A@1.1.0\"},"))
                .Should().Equal("Lib.A 1.1.0: SBOM にありますが、DLL を配布していません");

        [Theory]
        [InlineData("felicalib.dll")]
        [InlineData("ICCardManager.exe")]
        [InlineData(@"Tools\DebugDataViewer.exe")]
        public void 突き合わせ_配布するフォルダーがそろっていなければ検出する(string missing)
        {
            File.Delete(Path.Combine(Publish, missing));

            Problems().Should().Contain(p => p.StartsWith(Path.GetFileName(missing) + ": 配布するフォルダーにありません"));
        }

        [Fact]
        public void 突き合わせ_キャッシュに無いパッケージを検出する()
        {
            Directory.Delete(Path.Combine(Packages, "lib.b"), recursive: true);

            Problems().Should().Contain(p => p.StartsWith("Lib.B 2.0.0: NuGet パッケージが見つかりません"));
        }

        [Fact]
        public void 統合_部品と依存の和集合にし_ビルドのときだけ使うパッケージを除く()
        {
            var main = Sbom("App@1", new[] { "Lib.A@1.0.0", "Microsoft.NETFramework.ReferenceAssemblies.net48@1.0.3" }, "Lib.A@1.0.0", "Microsoft.NETFramework.ReferenceAssemblies.net48@1.0.3");
            var viewer = Sbom("App@1", new[] { "Lib.A@1.0.0", "Lib.B@2.0.0" }, "Lib.B@2.0.0");

            var result = Run("ConvertTo-Json -Compress -Depth 9 (Merge-Sbom -Sboms @((" + Q(main) + " | ConvertFrom-Json), (" + Q(viewer) + " | ConvertFrom-Json)))");

            result.ExitCode.Should().Be(0, result.StdErr);
            using var doc = JsonDocument.Parse(result.StdOut);
            doc.RootElement.GetProperty("components").EnumerateArray().Select(c => c.GetProperty("name").GetString())
                .Should().Equal("Lib.A", "Lib.B");
            var rows = doc.RootElement.GetProperty("dependencies").EnumerateArray().ToList();
            rows.Select(r => r.GetProperty("ref").GetString()).Should().Equal("App@1", "pkg:nuget/Lib.A@1.0.0", "pkg:nuget/Lib.B@2.0.0");
            rows[0].GetProperty("dependsOn").EnumerateArray().Select(d => d.GetString())
                .Should().Equal("pkg:nuget/Lib.A@1.0.0", "pkg:nuget/Lib.B@2.0.0");
        }

        [Fact]
        public void felicalibの部品は_実物の版と_起動時の検証と同じSHA256を持つ()
        {
            var result = Run("ConvertTo-Json -Compress -Depth 9 (New-FelicalibComponent -DllPath " + Q(Path.Combine(ProjectDir, "src", "ICCardManager", "felicalib.dll")) + ")");

            result.ExitCode.Should().Be(0, result.StdErr);
            using var doc = JsonDocument.Parse(result.StdOut);
            doc.RootElement.GetProperty("purl").GetString().Should().Be("pkg:github/tmurakam/felicalib@0.4.1");
            doc.RootElement.GetProperty("hashes")[0].GetProperty("content").GetString().Should().Be(FelicalibIntegrityGuard.ExpectedSha256);
        }

        [Fact]
        public void CycloneDXのツールは版の入ったURLとSHA256で固定されていること()
        {
            var result = Run("\"$($CycloneDxTool.Version) $($CycloneDxTool.Url) $($CycloneDxTool.Sha256)\"");

            result.StdOut.Trim().Should().MatchRegex(@"^(\d+\.\d+\.\d+) https://github\.com/CycloneDX/cyclonedx-dotnet/releases/download/v\1/CycloneDX\.\1\.nupkg [0-9a-f]{64}$");
        }

        /// <summary>SQLite の脆弱性は本体の版で公表されるので、NuGet パッケージの版（1.0.x）だけでは調べられない。</summary>
        [Fact]
        public void SQLiteの部品は_配布するDLLに埋め込まれた本体の版を持つ()
        {
            var interop = Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, "SQLite.Interop.dll", SearchOption.AllDirectories);
            interop.Should().NotBeEmpty();
            Directory.CreateDirectory(Path.Combine(Publish, "x86"));
            File.Copy(interop[0], Path.Combine(Publish, "x86", "SQLite.Interop.dll"));

            var result = Run("ConvertTo-Json -Compress -Depth 9 (New-SqliteComponent -PublishDirectory " + Q(Publish) + ")");

            result.ExitCode.Should().Be(0, result.StdErr);
            using var doc = JsonDocument.Parse(result.StdOut);
            var version = System.Data.SQLite.SQLiteConnection.SQLiteVersion;
            doc.RootElement.GetProperty("name").GetString().Should().Be("SQLite");
            doc.RootElement.GetProperty("version").GetString().Should().Be(version, "実際に読み込まれる SQLite の版と一致する");
            doc.RootElement.GetProperty("cpe").GetString().Should().Contain(":sqlite:sqlite:" + version + ":");
        }

        [Theory]
        [InlineData(null, null, "配布するフォルダーにありません")]
        [InlineData("\0no version\0", null, "読み取れません")]
        [InlineData("\03.46.1\0", "\03.50.0\0", "そろっていません")]
        public void SQLiteの版を1つに決められなければ失敗する(string? main, string? viewer, string message)
        {
            if (main != null) { Write(Path.Combine(Publish, "x86", "SQLite.Interop.dll"), main); }
            if (viewer != null) { Write(Path.Combine(Publish, "Tools", "x86", "SQLite.Interop.dll"), viewer); }

            var result = Run("New-SqliteComponent -PublishDirectory " + Q(Publish));

            result.ExitCode.Should().NotBe(0);
            result.StdErr.Should().Contain(message);
        }

        [Fact]
        public void 食い違いがあれば失敗し_SBOMの作成はその判定を必ず通る()
        {
            Write(Path.Combine(Publish, "Tools", "Unknown.dll"), "x");

            var result = Run("Assert-SbomMatchesPublish" + Arguments());

            result.ExitCode.Should().NotBe(0);
            result.StdErr.Should().Contain("一致しません");

            var main = File.ReadAllText(Path.Combine(ProjectDir, "tools", "new-sbom.ps1"));
            main = main.Substring(main.IndexOf("$projectRoot = ", StringComparison.Ordinal));
            main.IndexOf("\n    Assert-SbomMatchesPublish ", StringComparison.Ordinal).Should().BePositive()
                .And.BeLessThan(main.IndexOf("WriteAllText($output", StringComparison.Ordinal), "突き合わせてから書き出す");
            main.Should().Contain(@"src\ICCardManager\ICCardManager.csproj").And.Contain(@"tools\DebugDataViewer\DebugDataViewer.csproj");
        }

        /// <summary>
        /// 突き合わせの結果。felicalib.dll の SHA-256 は "abc" のもの。
        /// </summary>
        private string[] Problems(Func<string, string>? editSbom = null)
        {
            var result = Run("(Get-SbomProblems" + Arguments(editSbom) + ") -join \"`n\"");

            result.ExitCode.Should().Be(0, result.StdErr);
            return result.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private string Arguments(Func<string, string>? editSbom = null)
        {
            var components = new[] { ("Lib.A", "1.0.0"), ("Lib.B", "2.0.0"), ("System.Data.SQLite.Core", "1.0.119") }
                .Select(c => $"{{\"name\":\"{c.Item1}\",\"version\":\"{c.Item2}\",\"purl\":\"pkg:nuget/{c.Item1}@{c.Item2}\"}}")
                .Append("{\"name\":\"felicalib\",\"version\":\"0.4.1\",\"purl\":\"pkg:github/tmurakam/felicalib@0.4.1\",\"hashes\":[{\"alg\":\"SHA-256\"," +
                    "\"content\":\"ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad\"}]}")
                .Append(SqliteComponentJson);
            var sbom = "{\"components\":[" + string.Join(",", components) + "]}";

            sbom = editSbom?.Invoke(sbom) ?? sbom;
            return " -Sbom (" + Q(sbom) + " | ConvertFrom-Json) -PublishDirectory " + Q(Publish) + " -PackagesDirectory " + Q(Packages);
        }

        private static string Sbom(string root, string[] components, params string[] dependsOn)
            => "{\"metadata\":{\"component\":{\"bom-ref\":\"" + root + "\"}},\"components\":[" +
                string.Join(",", components.Select(c => "{\"name\":\"" + c.Split('@')[0] + "\",\"purl\":\"pkg:nuget/" + c + "\"}")) +
                "],\"dependencies\":[{\"ref\":\"" + root + "\",\"dependsOn\":[" + string.Join(",", dependsOn.Select(d => "\"pkg:nuget/" + d + "\"")) + "]}" +
                string.Concat(components.Select(c => ",{\"ref\":\"pkg:nuget/" + c + "\",\"dependsOn\":[]}")) + "]}";

        private static void Write(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private static ScriptResult Run(string command) => PowerShellScriptRunner.RunCommand(
            "$ErrorActionPreference = 'Stop'\n. " + Q(Path.Combine(ProjectDir, "tools", "new-sbom.ps1")) + "\n" + command);

        private static string Q(string value) => PowerShellScriptRunner.SingleQuote(value);
    }
}
