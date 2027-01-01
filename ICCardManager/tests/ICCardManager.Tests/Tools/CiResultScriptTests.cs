using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace ICCardManager.Tests.Tools;

/// <summary>
/// ci.yml の変更範囲の判定（changes）と結果の集約（ci-result）のスクリプトを、ワークフローから取り出して実行する（Issue #2502）。
/// </summary>
/// <remarks>
/// main のルールセットは ci-result だけを必須にしているので、ここの判定の誤りは「CI が失敗した PR をマージできる」か
/// 「どの PR もマージできない」になる。CI は pwsh で実行するが、ほかのスクリプトのテストと同じく Windows PowerShell 5.1 で実行する。
/// </remarks>
[Trait("Category", "Unit")]
public class CiResultScriptTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "ci-result-" + Guid.NewGuid().ToString("N"));

    public CiResultScriptTests() => Directory.CreateDirectory(_workDir);

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.GetFiles(_workDir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git のオブジェクトは読み取り専用
            }

            Directory.Delete(_workDir, recursive: true);
        }
        catch (IOException) { /* 一時フォルダーの後始末なので無視する */ }
        catch (UnauthorizedAccessException) { /* 同上 */ }
    }

    [Theory]
    [InlineData("success", "true", "success", "success", "success", 0)]
    [InlineData("success", "false", "skipped", "skipped", "skipped", 0)]
    [InlineData("success", "true", "failure", "success", "success", 1)]
    [InlineData("success", "true", "success", "success", "failure", 1)]
    [InlineData("success", "true", "success", "cancelled", "success", 1)]
    [InlineData("success", "true", "success", "skipped", "success", 1)]
    [InlineData("success", "false", "failure", "skipped", "skipped", 1)]
    [InlineData("success", "", "skipped", "skipped", "skipped", 1)]
    [InlineData("failure", "", "skipped", "skipped", "skipped", 1)]
    [InlineData("failure", "false", "skipped", "skipped", "skipped", 1)]
    [InlineData("cancelled", "true", "success", "success", "success", 1)]
    public void 集約は全ジョブの成功か文書だけのPRのスキップに限って成功する(
        string changes, string code, string test, string quality, string warnings, int expectedExitCode)
    {
        var outputs = code.Length == 0 ? "{}" : $"{{ \"code\": \"{code}\" }}";
        var needs = $@"{{ ""changes"": {{ ""result"": ""{changes}"", ""outputs"": {outputs} }},
  ""build-and-test"": {{ ""result"": ""{test}"", ""outputs"": {{}} }},
  ""code-quality"": {{ ""result"": ""{quality}"", ""outputs"": {{}} }},
  ""build-warnings"": {{ ""result"": ""{warnings}"", ""outputs"": {{}} }} }}";

        var result = PowerShellScriptRunner.RunCommand(
            "$ErrorActionPreference = 'Stop'\n$env:NEEDS = " + PowerShellScriptRunner.SingleQuote(needs) + "\n" + StepRun("ci-result", "Aggregate job results"));

        result.ExitCode.Should().Be(expectedExitCode, result.StdOut + result.StdErr);
        result.StdOut.Contains("::error::").Should().Be(expectedExitCode != 0, result.StdOut);
    }

    [Theory]
    [InlineData("README.md", "false")]
    [InlineData("アプリ/設計書.md", "false")]
    [InlineData("docs/図.png", "false")]
    [InlineData("アプリ/docs/図.png", "true")]
    [InlineData("アプリ/App.cs", "true")]
    [InlineData("CLAUDE.md", "true")]
    [InlineData(".github/workflows/ci.yml", "true")]
    public void 変更範囲は文書だけのPRに限ってコードの変更なしと判定する(string changedFile, string expected)
    {
        CreatePullRequestMerge(() => WriteFile(changedFile, "変更後"));

        RunScope("pull_request").Should().Be((0, expected));
    }

    [Fact]
    public void 変更範囲は文書とコードの両方を変えるPRをコードの変更ありと判定する()
    {
        CreatePullRequestMerge(() =>
        {
            WriteFile("README.md", "変更後");
            WriteFile("App.cs", "変更後");
        });

        RunScope("pull_request").Should().Be((0, "true"));
    }

    [Fact]
    public void 変更範囲はコードを文書へ改名したPRをコードの変更ありと判定する()
    {
        CreatePullRequestMerge(() => File.Move(Path.Combine(_workDir, "Base.cs"), Path.Combine(_workDir, "Base.md")));

        RunScope("pull_request").Should().Be((0, "true"));
    }

    [Fact]
    public void 変更範囲はbaseだけの変更をPRの変更と数えない()
    {
        CreatePullRequestMerge(() => WriteFile("README.md", "変更後"), () => WriteFile("Other.cs", "base の変更"));

        RunScope("pull_request").Should().Be((0, "false"));
    }

    [Fact]
    public void 変更範囲はpushでは判定せず常にコードの変更ありとする()
    {
        RunScope("push").Should().Be((0, "true"));
    }

    [Fact]
    public void 変更範囲はマージコミットでないとき文書だけとせず失敗する()
    {
        InitializeRepository();

        var (exitCode, code) = RunScope("pull_request");

        exitCode.Should().NotBe(0);
        code.Should().BeNull();
    }

    private (int ExitCode, string? Code) RunScope(string eventName)
    {
        var output = Path.Combine(_workDir, ".git-output-" + Guid.NewGuid().ToString("N"));
        var result = PowerShellScriptRunner.RunCommand(
            "$ErrorActionPreference = 'Stop'\n" +
            "Set-Location -LiteralPath " + PowerShellScriptRunner.SingleQuote(_workDir) + "\n" +
            "$env:GITHUB_EVENT_NAME = " + PowerShellScriptRunner.SingleQuote(eventName) + "\n" +
            "$env:GITHUB_OUTPUT = " + PowerShellScriptRunner.SingleQuote(output) + "\n" +
            StepRun("changes", "Detect change scope"));
        var line = File.Exists(output) ? File.ReadAllText(output, Encoding.UTF8).Trim() : null;
        line?.Should().StartWith("code=");
        return (result.ExitCode, line?.Substring("code=".Length));
    }

    private void InitializeRepository()
    {
        Git("init -q -b main");
        WriteFile("Base.cs", "元の内容を改名の検出に足りる長さで置く");
        Commit();
    }

    /// <summary>GitHub が pull_request で checkout させるのと同じ、base を 1 つ目の親に持つマージコミットを HEAD にする。</summary>
    private void CreatePullRequestMerge(Action change, Action? baseChange = null)
    {
        InitializeRepository();
        Git("checkout -q -b feature");
        change();
        Commit();
        Git("checkout -q main");
        if (baseChange != null)
        {
            baseChange();
            Commit();
        }

        Git("merge -q --no-ff -m merge feature");
    }

    private void Commit()
    {
        Git("add -A");
        Git("commit -q -m test");
    }

    private void WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(_workDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private void Git(string arguments)
    {
        var psi = new ProcessStartInfo("git", "-c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false -c core.autocrlf=false " + arguments)
        {
            WorkingDirectory = _workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(psi)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.Should().Be(0, $"git {arguments}: {error}");
    }

    /// <summary>
    /// ステップの <c>run:</c>。GitHub Actions が <c>shell: pwsh</c> のスクリプトの末尾に付け足す 1 行も再現する —
    /// 最後に実行したコマンドの終了コード（<c>git diff --quiet</c> の「差分あり」は 1）がステップの結果になる。
    /// </summary>
    private static string StepRun(string jobName, string stepName)
    {
        var path = Path.Combine(PowerShellScriptRunner.RepositoryRoot, ".github", "workflows", "ci.yml");
        var stream = new YamlStream();
        stream.Load(new StringReader(File.ReadAllText(path, Encoding.UTF8)));
        var job = (YamlMappingNode)stream.Documents.Single().RootNode["jobs"][jobName];
        var step = ((YamlSequenceNode)job["steps"]).Children.Single(s => ((YamlScalarNode)s["name"]).Value == stepName);
        ((YamlScalarNode)step["shell"]).Value.Should().Be("pwsh");
        return ((YamlScalarNode)step["run"]).Value! +
               "\nif ((Test-Path -LiteralPath variable:\\LASTEXITCODE)) { exit $LASTEXITCODE }\n";
    }
}
