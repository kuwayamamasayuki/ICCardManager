#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace ICCardManager.Tests;

/// <summary>
/// テストの静的なスキップ（<c>Skip = "…"</c>）が、許可した 1 件から増えていないことの静的検査（Issue #2512）
/// </summary>
/// <remarks>
/// <para>
/// 静的検査とテストが品質の拠り所なので、失敗したテストをスキップして緑にする変更を止める。スキップしたテストは
/// 失敗として数えられず、CI の結果からは気付けない。
/// </para>
/// <para>
/// 属性の名前では絞らず、<c>Skip</c> という名前への代入をすべて数える。名前で絞ると、派生した属性・別名・
/// 新しいデータ属性が検査から黙って外れるため（#1764）。派生した属性が位置引数で理由を受け取る形は、
/// 使う側に <c>Skip</c> の文字が現れないので、属性のコンストラクタの中の代入を検出する。
/// </para>
/// <para>
/// 対象外: <c>Skip.If</c> / <c>Skip.IfNot</c> による実行時のスキップ（UI テストが環境の有無の判定に使う）。
/// 検出できない形: テストや <c>[Fact]</c> の削除・コメントアウト、<c>#if</c> や csproj でのコンパイルからの除外、
/// 本体の先頭での <c>return</c>、外部のパッケージの属性が内部で行う <c>Skip</c> の設定、リフレクション、
/// 無条件の <c>Skip.If(true, …)</c>、<c>[Trait("Category", "UI")]</c> 等を付けて CI のフィルターから外す形。
/// </para>
/// </remarks>
public class TestSkipConventionTests
{
    /// <summary>許可するスキップ。1 行が 1 か所の指定に対応する</summary>
    /// <remarks>
    /// テストを緑にするために行を足さない（CLAUDE.md「検証と情報の扱い」）。足すときは、自動では実行できない理由と、
    /// 同じ回帰を検出する別のテストを書く。
    /// </remarks>
    private static readonly (string File, string Name, string Reason)[] AllowedSkips =
    {
        ("ICCardManager.Tests/Data/DbContextSharedModeTests.cs", "UNCパス経由でSQLite接続が可能であること",
            "実機の共有フォルダーが必要な手動の診断（Issue #2107）。UNC の変換の回帰は DbContextSharedModeDetectionTests.BuildConnectionString_* が検出する"),
    };

    [Fact]
    public void 静的なスキップは許可した一覧と一致すること()
    {
        var problems = FindProblems(LoadTestSources(), AllowedSkips);

        problems.Should().BeEmpty(
            "テストを緑にする目的でスキップしない（Issue #2512）。失敗の原因を直すこと。" +
            "自動で実行できない正当な理由があるときだけ、利用者の確認を取って AllowedSkips へ理由と共に追加する。" +
            "一覧に対応するスキップが無くなったら、その行を削除する");
    }

    [Fact]
    public void 許可した一覧のすべてに理由があること()
    {
        AllowedSkips.Should().OnlyContain(a => !string.IsNullOrWhiteSpace(a.Reason));
    }

    /// <summary>
    /// 実際の全ファイルで、末尾に足したスキップを検出できること
    /// </summary>
    /// <remarks>
    /// コメント・文字列の読み飛ばしが途中で狂うと、それ以降が文字列扱いになって検査が黙って外れる。
    /// 両方のテストプロジェクトを読んでいることも併せて見る。
    /// </remarks>
    [Fact]
    public void すべてのテストソースの末尾まで検査が届くこと()
    {
        var sources = LoadTestSources();

        sources.Should().Contain(s => s.File.StartsWith("ICCardManager.Tests/", StringComparison.Ordinal));
        sources.Should().Contain(s => s.File.StartsWith("ICCardManager.UITests/", StringComparison.Ordinal));
        sources
            .Where(s => FindSkips(s.Source + "\n[Fact(Skip = \"x\")]\npublic void 末尾のテスト() { }").LastOrDefault().Name != "末尾のテスト")
            .Select(s => s.File)
            .Should().BeEmpty("ファイルの末尾まで、コードとして読めている必要がある");
    }

    [Theory]
    // 属性の引数
    [InlineData("[Fact(Skip = \"理由\")]\npublic void T() { }", "T")]
    [InlineData("[Fact(Skip=\"理由\")] public async Task T() { }", "T")]
    [InlineData("[Fact(DisplayName = \"a\", Skip\t=\n    @\"理由\")]\npublic void T() { }", "T")]
    [InlineData("[Xunit.FactAttribute(\n    Timeout = 1,\n    Skip /* 注 */ =\n        \"理由\")]\n[Trait(\"a\", \"b]\")]\n// 注\npublic void T() { }", "T")]
    [InlineData("[Trait(\"a\", \"b\"), Theory(Skip = \"理由\")]\n[InlineData(1)]\npublic void T(int x) { }", "T")]
    [InlineData("[Theory]\n[InlineData(new[] { 1 }, typeof(int[]), Skip = \"理由\")]\npublic void T(int[] x, Type t) { }", "T")]
    [InlineData("[Theory]\n[MemberData(nameof(Data), Skip = \"理由\")]\npublic void T<TValue>(TValue x) { }", "T")]
    [InlineData("[SkippableFact(Skip = \"理由\")]\npublic void T() { }", "T")]
    // 定数・連結・補間・逐語的な識別子
    [InlineData("[Fact(Skip = Reason)]\npublic void T() { }", "T")]
    [InlineData("[Fact(Skip = Reasons.Flaky + \"追記\")]\npublic void T() { }", "T")]
    [InlineData("[Fact(Skip = $\"{Reason}\")]\npublic void T() { }", "T")]
    [InlineData("[Fact(@Skip = \"理由\")]\npublic void T() { }", "T")]
    // コンパイル条件の内側
    [InlineData("#if DEBUG\n[Fact(Skip = \"理由\")]\n#endif\npublic void T() { }", "T")]
    // 派生した属性
    [InlineData("class SlowFactAttribute : FactAttribute { public SlowFactAttribute(string r) { Skip = r; } }", "SlowFactAttribute")]
    [InlineData("class SlowFactAttribute : FactAttribute { public SlowFactAttribute() => this.Skip = \"理由\"; }", "SlowFactAttribute")]
    [InlineData("class SlowFactAttribute : FactAttribute { public SlowFactAttribute() { base.Skip ??= \"理由\"; } }", "SlowFactAttribute")]
    [InlineData("class SlowFactAttribute : FactAttribute { public override string Skip => \"理由\"; }", "SlowFactAttribute")]
    [InlineData("class SlowFactAttribute : FactAttribute { public override string? Skip { get => \"理由\"; set { } } }", "SlowFactAttribute")]
    // 属性のインスタンスへの代入
    [InlineData("class Source { object M() => new InlineDataAttribute(1) { Skip = \"理由\" }; }", "Source")]
    public void 静的なスキップを検出してテスト名を返すこと(string source, string expectedName)
    {
        FindSkips(source).Select(s => s.Name).Should().Equal(expectedName);
        FindSkips(source.Replace("\n", "\r\n")).Select(s => s.Name).Should().Equal(expectedName);
    }

    [Theory]
    [InlineData("[Fact]\npublic void Skip() { }")]
    // コメント・文字列の中の記述
    [InlineData("// [Fact(Skip = \"理由\")]\n[Fact]\npublic void T() { }")]
    [InlineData("/* [Fact(Skip = \"理由\")] */\n/// <c>Skip = \"…\"</c>\n[Fact]\npublic void T() { }")]
    [InlineData("[Fact(DisplayName = \"Skip = 1 件\")]\npublic void T() { }")]
    [InlineData("var s = \"[Fact(Skip = \\\"理由\\\")]\";")]
    [InlineData("var s = @\"\n[Fact(Skip = \"\"理由\"\")]\npublic void T() { }\";")]
    // 実行時のスキップ
    [InlineData("[SkippableFact]\npublic void T() { Skip.If(x == null, \"理由\"); Skip.IfNot(ok); }")]
    // 別の識別子・代入ではない使用
    [InlineData("var ShouldSkip = true; SkipCount = 3; var y = rows.Skip(1);")]
    [InlineData("var s = action switch { ImportAction.Skip => \"スキップ\", _ => \"\" };")]
    [InlineData("var b = a.Skip == \"x\" || a.Skip != null;")]
    // 理由の文字列ではない値（スキップにならない）
    [InlineData("[Fact(Skip = null)]\npublic void T() { }")]
    [InlineData("enum ImportAction { Add = 0, Skip = 1 }")]
    public void スキップではない記述を検出しないこと(string source)
    {
        FindSkips(source).Should().BeEmpty();
    }

    [Fact]
    public void 行番号は元のソースの行を指すこと()
    {
        FindSkips("/* 1\n2 */\n[Fact(\n    Skip = \"理由\")]\npublic void T() { }")
            .Should().Equal((4, "T"));
    }

    [Fact]
    public void 一覧との照合は未許可と重複と古い行をすべて報告すること()
    {
        var allowed = new[] { ("A.cs", "T", "理由") };
        const string One = "[Fact(Skip = \"r\")]\npublic void T() { }\n";

        FindProblems(new[] { ("A.cs", One) }, allowed).Should().BeEmpty();

        FindProblems(new[] { ("A.cs", One.Replace("T()", "U()") + One) }, allowed)
            .Should().ContainSingle().Which.Should().Contain("A.cs:1").And.Contain("U");
        FindProblems(new[] { ("A.cs", One), ("B.cs", One) }, allowed)
            .Should().ContainSingle("同じ名前でもファイルが違えば別のテスト").Which.Should().Contain("B.cs:1");
        FindProblems(new[] { ("A.cs", One + One) }, allowed)
            .Should().ContainSingle("許可の 1 行で認めるのは 1 か所だけ").Which.Should().Contain("A.cs:3");
        FindProblems(new[] { ("A.cs", "[Fact]\npublic void T() { }") }, allowed)
            .Should().ContainSingle("実在しない許可は、次に足されたスキップを黙って通す").Which.Should().Contain("古い許可");
    }

    private static IReadOnlyList<string> FindProblems(
        IEnumerable<(string File, string Source)> sources,
        IEnumerable<(string File, string Name, string Reason)> allowed)
    {
        var unused = allowed.Select(a => (a.File, a.Name)).ToList();
        var problems = new List<string>();

        foreach (var (file, source) in sources)
        {
            foreach (var (line, name) in FindSkips(source))
            {
                // 使った許可は取り除く（1 行で 2 か所を認めない）
                if (!unused.Remove((file, name)))
                {
                    problems.Add($"許可の無いスキップ: {file}:{line} {name}");
                }
            }
        }

        problems.AddRange(unused.Select(a => $"古い許可（対応するスキップが無い）: {a.File} {a.Name}"));
        return problems;
    }

    /// <summary>
    /// 静的なスキップの行番号（1 始まり）と名前を返す。名前は、属性の引数ならテストメソッド、それ以外なら直前に宣言された型
    /// </summary>
    private static IReadOnlyList<(int Line, string Name)> FindSkips(string source)
    {
        var code = TestSourceInspection.ToCodeOnlyPreservingLines(source);

        return SkipSetting.Matches(code).Cast<Match>()
            .Select(m => (
                code.Take(m.Index).Count(c => c == '\n') + 1,
                IsInsideAttribute(code, m.Index) ? GetAttributedMethodName(code, m.Index) : GetPrecedingTypeName(code, m.Index)))
            .ToList();
    }

    /// <summary>閉じていない最も内側の括弧（丸括弧を除く）が <c>[</c> なら属性の引数とみなす</summary>
    private static bool IsInsideAttribute(string code, int index)
    {
        var closed = 0;
        for (var i = index - 1; i >= 0; i--)
        {
            switch (code[i])
            {
                case ']':
                case '}':
                    closed++;
                    break;
                case '[':
                case '{':
                    if (closed == 0)
                    {
                        return code[i] == '[';
                    }

                    closed--;
                    break;
            }
        }

        return false;
    }

    private static string GetAttributedMethodName(string code, int index)
    {
        // いまの属性を閉じ、続く属性も読み飛ばして、メソッドの宣言の先頭へ進む
        var depth = 1;
        var i = index;
        for (; i < code.Length && (depth > 0 || code[i] == '[' || char.IsWhiteSpace(code[i])); i++)
        {
            depth += code[i] == '[' ? 1 : code[i] == ']' ? -1 : 0;
        }

        var match = MethodDeclarationHead.Match(code, i);
        return match.Success ? match.Groups["name"].Value : "（メソッド名を取れない宣言）";
    }

    private static string GetPrecedingTypeName(string code, int index)
    {
        var match = TypeDeclaration.Matches(code.Substring(0, index)).Cast<Match>().LastOrDefault();
        return match?.Groups["name"].Value ?? "（型の外）";
    }

    private static IReadOnlyList<(string File, string Source)> LoadTestSources()
    {
        var testsRoot = Path.Combine(TestPaths.GetSolutionRoot(), "tests");
        var separator = Path.DirectorySeparatorChar;

        return Directory.EnumerateFiles(testsRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}") && !f.Contains($"{separator}bin{separator}"))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => (f.Substring(testsRoot.Length).TrimStart(separator).Replace('\\', '/'), File.ReadAllText(f)))
            .ToList();
    }

    /// <summary><c>Skip</c> への代入（<c>null</c> と数値は理由にならないので除く）と、文字列型の <c>Skip</c> プロパティの宣言</summary>
    private static readonly Regex SkipSetting = new(
        @"(?<!\w)@?Skip\s*(?:\?\?)?=(?![=>])(?!\s*(?:null|\d+)\s*[,;)}\]])" +
        @"|\b[Ss]tring\??\s+@?Skip\s*(?:=>|\{)",
        RegexOptions.Compiled);

    private static readonly Regex MethodDeclarationHead = new(
        @"\G[^(){};=]*?(?<name>\w+)\s*(?:<[^<>()]*>)?\s*\(", RegexOptions.Compiled);

    private static readonly Regex TypeDeclaration = new(
        @"\b(?:class|struct|record|interface)\s+(?<name>\w+)", RegexOptions.Compiled);
}
