using System;
using System.IO;
using System.Text;
using FluentAssertions;
using Xunit;

namespace ICCardManager.Tests.Tools;

/// <summary>
/// <c>tools/check-vulnerable-packages.ps1</c>（Issue #2501）の判定のテスト。
/// </summary>
/// <remarks>
/// 入力は SDK 8.0.423 の <c>dotnet list package --vulnerable --include-transitive --format json</c> の実際の出力を写した。
/// 以前は表の文字列を正規表現で読んでおり、推移的依存だけの脆弱性を見つけてもジョブが成功で終わっていた。
/// 「判定できない」（終了コード 2）を「脆弱性なし」（0）と取り違えないことを、失敗の形ごとに固定する。
/// </remarks>
[Trait("Category", "Unit")]
public class CheckVulnerablePackagesScriptTests : IDisposable
{
    private const string NuGetOrg = "https://api.nuget.org/v3/index.json";

    private const string Advisory = "https://github.com/advisories/GHSA-5crp-9r3c-p9vr";

    private const string CleanProject = @"{ ""path"": ""D:/交通系/src/App.csproj"" }";

    private const string Vulnerabilities = @"""vulnerabilities"": [ { ""severity"": ""High"", ""advisoryurl"": """ + Advisory + @""" } ]";

    private readonly string _jsonPath = Path.Combine(Path.GetTempPath(), "vulnerable-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose()
    {
        try { File.Delete(_jsonPath); } catch (IOException) { /* 一時ファイルの後始末なので無視する */ }
    }

    [Fact]
    public void 脆弱なパッケージが無ければ成功する()
    {
        var result = Run(Report(CleanProject + "," + CleanProject));

        result.ExitCode.Should().Be(0, result.StdOut);
        result.StdOut.Should().Contain("既知の脆弱性を持つパッケージはありません").And.NotContain("::error::");
    }

    [Fact]
    public void 推移的依存だけが脆弱でも失敗する()
    {
        var result = Run(Report(CleanProject + "," + VulnerableProject(
            @"""transitivePackages"": [ { ""id"": ""Newtonsoft.Json"", ""resolvedVersion"": ""12.0.1"", " + Vulnerabilities + " } ]")));

        result.ExitCode.Should().Be(1, result.StdOut);
        result.StdOut.Should().Contain("::error::Newtonsoft.Json 12.0.1（推移的依存）").And.Contain("High").And.Contain(Advisory)
            .And.Contain("App.csproj net48");
    }

    [Fact]
    public void 直接依存が脆弱なら失敗する()
    {
        var result = Run(Report(VulnerableProject(
            @"""topLevelPackages"": [ { ""id"": ""YamlDotNet"", ""requestedVersion"": ""16.3.0"", ""resolvedVersion"": ""16.3.0"", " + Vulnerabilities + " } ]")));

        result.ExitCode.Should().Be(1, result.StdOut);
        result.StdOut.Should().Contain("::error::YamlDotNet 16.3.0（直接依存）");
    }

    [Fact]
    public void ハイフンを含む名前とプレリリース版と未知の重大度でも見落とさない()
    {
        var result = Run(Report(VulnerableProject(
            @"""topLevelPackages"": [ { ""id"": ""my-package"", ""resolvedVersion"": ""1.0.0-beta.1"", ""vulnerabilities"": [ { ""severity"": ""Extreme"" } ] } ]," +
            @"""transitivePackages"": [ { ""id"": ""Other"", ""resolvedVersion"": ""2.0.0"" } ]")));

        result.ExitCode.Should().Be(1, result.StdOut);
        result.StdOut.Should().Contain("my-package 1.0.0-beta.1（直接依存）").And.Contain("Extreme");
        result.StdOut.Should().Contain("Other 2.0.0（推移的依存）", "--vulnerable の結果に載ったパッケージは、詳細が無くても脆弱とみなす");
    }

    /// <summary>入力が「脆弱性なし」と区別できない・読めないときは、成功にせず終了コード 2 で失敗する。</summary>
    [Theory]
    [InlineData("", "version 1")]
    [InlineData("error: ソースのサービス インデックスを読み込めません。", "JSON として読めません")]
    [InlineData("{}", "version 1")]
    [InlineData(@"{ ""version"": 2, ""sources"": [ """ + NuGetOrg + @""" ], ""projects"": [ " + CleanProject + " ] }", "version 1")]
    [InlineData(@"{ ""version"": 1, ""parameters"": ""--vulnerable --include-transitive"", ""sources"": [ """ + NuGetOrg + @""" ] }", "プロジェクトが 0 件")]
    [InlineData(@"{ ""version"": 1, ""parameters"": ""--vulnerable --include-transitive"", ""sources"": [ """ + NuGetOrg + @""" ], ""projects"": [] }", "プロジェクトが 0 件")]
    [InlineData(@"{ ""version"": 1, ""sources"": [ """ + NuGetOrg + @""" ], ""projects"": [ " + CleanProject + " ] }", "--vulnerable を付けずに")]
    [InlineData(@"{ ""version"": 1, ""parameters"": ""--vulnerable"", ""sources"": [ """ + NuGetOrg + @""" ], ""projects"": [ " + CleanProject + " ] }", "--include-transitive を付けずに")]
    [InlineData(@"{ ""version"": 1, ""parameters"": ""--vulnerable --include-transitive"", ""projects"": [ " + CleanProject + " ] }", "nuget.org")]
    [InlineData(@"{ ""version"": 1, ""parameters"": ""--vulnerable --include-transitive"", ""sources"": [ ""D:/local-feed"" ], ""projects"": [ " + CleanProject + " ] }", "nuget.org")]
    [InlineData(@"{ ""version"": 1, ""parameters"": ""--vulnerable --include-transitive"", ""problems"": [ { ""level"": ""error"", ""text"": ""アセット ファイルが見つかりません"" } ], ""sources"": [ """ + NuGetOrg + @""" ], ""projects"": [ " + CleanProject + " ] }", "アセット ファイルが見つかりません")]
    [InlineData(@"{ ""version"": 1, ""parameters"": ""--vulnerable --include-transitive"", ""sources"": [ """ + NuGetOrg + @""" ], ""projects"": [ { ""path"": ""a"", ""frameworks"": [ { ""framework"": ""net48"", ""packages"": [] } ] } ] }", "パッケージを読み取れません")]
    public void 判定できない入力は脆弱性なしとせず失敗する(string json, string expectedReason)
    {
        var result = Run(json);

        result.ExitCode.Should().Be(2, result.StdOut);
        result.StdOut.Should().Contain("::error::脆弱性の有無を判定できませんでした").And.Contain(expectedReason);
        result.StdOut.Should().NotContain("既知の脆弱性を持つパッケージはありません");
    }

    [Fact]
    public void 入力のファイルが無いときも失敗する()
    {
        var result = PowerShellScriptRunner.Run(ScriptPath, new[] { "-JsonPath", _jsonPath });

        result.ExitCode.Should().Be(2, result.StdOut);
    }

    [Fact]
    public void 警告だけの問題は表示して判定を続ける()
    {
        var result = Run(@"{ ""version"": 1, ""parameters"": ""--vulnerable --include-transitive"", ""problems"": [ { ""level"": ""warning"", ""text"": ""注意"" } ], ""sources"": [ """ + NuGetOrg + @""" ], ""projects"": [ " + CleanProject + " ] }");

        result.ExitCode.Should().Be(0, result.StdOut);
        result.StdOut.Should().Contain("::warning::").And.Contain("注意");
    }

    private static string ScriptPath =>
        Path.Combine(PowerShellScriptRunner.RepositoryRoot, "ICCardManager", "tools", "check-vulnerable-packages.ps1");

    private static string Report(string projects) =>
        @"{ ""version"": 1, ""parameters"": ""--vulnerable --include-transitive"", ""sources"": [ """ + NuGetOrg + @""" ], ""projects"": [ " + projects + " ] }";

    private static string VulnerableProject(string packages) =>
        @"{ ""path"": ""D:/交通系/src/App.csproj"", ""frameworks"": [ { ""framework"": ""net48"", " + packages + " } ] }";

    private ScriptResult Run(string json)
    {
        File.WriteAllText(_jsonPath, json, new UTF8Encoding(false));
        return PowerShellScriptRunner.Run(ScriptPath, new[] { "-JsonPath", _jsonPath });
    }
}
