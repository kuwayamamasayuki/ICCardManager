using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using Xunit;

namespace ICCardManager.Tests.Tools;

/// <summary>
/// <c>tools/pr-checks.ps1</c>（Issue #2502）の判定と、bump-version.ps1 がその結果を待ってからマージすることのテスト。
/// </summary>
/// <remarks>
/// main のルールセットは ci-result の成功を必須にしている。以前の bump-version.ps1 は 5 分で待つのをやめてマージを試みており、
/// CI（4〜5 分）が少し遅れるとマージが拒否されてリリースが止まる。
/// </remarks>
[Trait("Category", "Unit")]
public class PrChecksScriptTests
{
    private static string ToolPath(string name) => Path.Combine(PowerShellScriptRunner.RepositoryRoot, "ICCardManager", "tools", name);

    /// <summary>入力は <c>gh pr checks</c> の行（<c>|</c> をタブに置き換える）を <c>;</c> で並べたもの。</summary>
    [Theory]
    [InlineData("build-warnings|pass|2m|url;ci-result|pass|5s|url", "pass")]
    [InlineData("build-warnings|skipping|0|url;ci-result|pass|5s|url", "pass")]
    [InlineData("changes|pass|10s|url", "pending")] // 集約ジョブがまだ現れていない
    [InlineData("build-warnings|pending|0|url;ci-result|pass|5s|url", "pending")]
    [InlineData("build-warnings|pass|2m|url;ci-result|pending|0|url", "pending")]
    [InlineData("build-warnings|pass|2m|url;ci-result|fail|5s|url", "fail")]
    [InlineData("test-count-sync|fail|2m|url;ci-result|pass|5s|url", "fail")]
    [InlineData("ci-result|cancel|5s|url", "fail")]
    [InlineData("ci-result|skipping|0|url", "pending")]
    [InlineData("failover-test|pending|0|url", "pending")] // 名前に fail を含むだけでは失敗としない
    [InlineData("no checks reported on the 'chore/bump-version-1.2.3' branch", "pending")]
    [InlineData("", "pending")]
    public void チェックの一覧から状態を判定する(string rows, string expected)
    {
        var lines = string.Join(",", rows.Split(';').Select(r => PowerShellScriptRunner.SingleQuote(r.Replace('|', '\t'))));

        var result = PowerShellScriptRunner.RunCommand(
            "$ErrorActionPreference = 'Stop'\n. " + PowerShellScriptRunner.SingleQuote(ToolPath("pr-checks.ps1")) + "\n" +
            "Write-Output (Get-PrCheckState -Lines @(" + lines + "))");

        result.ExitCode.Should().Be(0, result.StdErr);
        result.StdOut.Trim().Should().Be(expected);
    }

    [Fact]
    public void 必須のチェックの名前がci_ymlの集約ジョブの名前と一致する()
    {
        File.ReadAllText(ToolPath("pr-checks.ps1"), Encoding.UTF8).Should().Contain("$RequiredCheckName = 'ci-result'");
        File.ReadAllText(Path.Combine(PowerShellScriptRunner.RepositoryRoot, ".github", "workflows", "ci.yml"), Encoding.UTF8)
            .Should().Contain("\n  ci-result:");
    }

    [Fact]
    public void bump_versionは成功と判定したときだけマージする()
    {
        var script = File.ReadAllText(ToolPath("bump-version.ps1"), Encoding.UTF8).Replace("\r\n", "\n");

        script.Should().Contain(". (Join-Path $ScriptDir \"pr-checks.ps1\")");
        var guard = script.IndexOf("if ($checkState -ne 'pass') {", System.StringComparison.Ordinal);
        var merge = script.IndexOf("Invoke-Gh pr merge", System.StringComparison.Ordinal);
        guard.Should().BePositive();
        merge.Should().BeGreaterThan(guard);
        script.Substring(guard, merge - guard).Should().MatchRegex(@"\n        exit 1\n    \}\n", "成功以外はマージの前に終了する");
        script.IndexOf("Invoke-Gh pr merge", merge + 1, System.StringComparison.Ordinal).Should().Be(-1, "判定を通らないマージの経路を作らない");
    }
}
