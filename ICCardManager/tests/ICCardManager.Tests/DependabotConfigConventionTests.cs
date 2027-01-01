#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace ICCardManager.Tests;

/// <summary>
/// <c>.github/dependabot.yml</c> の静的検査（Issue #2503・Issue #2510）。
/// </summary>
/// <remarks>
/// NuGet では、<c>ignore</c> の <c>update-types</c>（<c>version-update:semver-major</c> 等）が名前に反して
/// セキュリティ更新にも当たる（dependabot-core の NuGetUpdater）。修正版がメジャー更新にしか無い CVE-2026-142212 で
/// PR が作られず、ジョブは成功で終わっていた。また、利用者の PC に入る DebugDataViewer が監視対象から漏れていた。
/// どちらも設定を見ただけでは気付けないため、ここで固定する。
/// 公開直後の版を取り込まない待機期間（<c>cooldown</c>）が、消えたり短くなったりしないことも確かめる。
/// </remarks>
public class DependabotConfigConventionTests
{
    /// <summary>通常の更新を待つ日数の下限。</summary>
    private const int MinimumCooldownDays = 7;

    /// <summary>GitHub が受け付ける日数の上限。</summary>
    private const int MaximumCooldownDays = 90;

    private static string RepositoryRoot => Path.GetDirectoryName(TestPaths.GetSolutionRoot())!;

    private static readonly string[] SampleProjects = { "/src/App", "/tools/Viewer" };

    /// <summary>サンプルの csproj が参照するパッケージと版。</summary>
    private static readonly (string Name, Version Version)[] SamplePackages = { ("Paid", new Version(7, 5, 0)) };

    private const string SampleConfig = @"version: 2
updates:
  - package-ecosystem: ""nuget""
    directories:
      - ""/src/App""
      - ""/tools/Viewer""
    cooldown:
      default-days: 7
      semver-major-days: 30
    open-pull-requests-limit: 10
    groups:
      together:
        patterns:
          - ""Ext.*""
      all:
        group-by: dependency-name
        exclude-patterns:
          - ""Ext.*""
      security:
        applies-to: security-updates
    ignore:
      # 理由
      - dependency-name: ""Paid""
        versions: ["">= 8.0.0""]
  - package-ecosystem: ""github-actions""
    directory: ""/""
    cooldown:
      default-days: 14
    ignore:
      # 理由
      - dependency-name: ""actions/checkout""
        versions: ["">= 8.0.0""]
";

    [Fact]
    public void 検査が正しい設定を違反としないこと()
        => Violations(SampleConfig, SampleProjects, SamplePackages).Should().BeEmpty();

    [Theory]
    [InlineData("      - \"/tools/Viewer\"\n", "", "/tools/Viewer が監視対象にない")]
    [InlineData("\"/tools/Viewer\"", "\"/tools/*\"", "/tools/Viewer が監視対象にない")]
    [InlineData("\"/tools/Viewer\"", "\"/tools/Viewer\"\n      - \"/tools/Gone\"", "/tools/Gone に csproj が無い")]
    [InlineData("\"/tools/Viewer\"", "\"/tools/Viewer\"\n      - \"/src/App\"", "/src/App が重複している")]
    [InlineData("versions: [\">= 8.0.0\"]", "update-types: [\"version-update:semver-major\"]", "Paid: update-types を使っている")]
    [InlineData("versions: [\">= 8.0.0\"]", "versions: [\">= 8.0.0\"]\n        update-types: [\"version-update:semver-major\"]", "Paid: update-types を使っている")]
    [InlineData("        versions: [\">= 8.0.0\"]\n", "", "Paid: 版の範囲（versions）が無い")]
    [InlineData("versions: [\">= 8.0.0\"]", "versions: []", "Paid: 版の範囲（versions）が無い")]
    [InlineData("versions: [\">= 8.0.0\"]", "versions: [\">= 0\"]", "Paid: 版の範囲が下限付き（>= X.Y.Z、X は 1 以上）でない")]
    [InlineData("versions: [\">= 8.0.0\"]", "versions: [\"*\"]", "Paid: 版の範囲が下限付き（>= X.Y.Z、X は 1 以上）でない")]
    [InlineData("versions: [\">= 8.0.0\"]", "versions: [\">= 7.5.0\"]", "Paid: 版の範囲が現在の版 7.5.0 を含む")]
    [InlineData("\"Paid\"", "\"Gone\"", "Gone: どの csproj も参照していない")]
    [InlineData("\"Paid\"", "\"*\"", "*: 名前にワイルドカードを使っている")]
    [InlineData("      # 理由\n", "", "Paid: 直前の行に理由のコメントが無い")]
    [InlineData("    ignore:", "    target-branch: \"develop\"\n    ignore:", "nuget: target-branch はセキュリティ更新に設定が効かなくなる")]
    [InlineData("    ignore:", "    allow:\n      - dependency-name: \"X\"\n    ignore:", "nuget: allow は監視対象のパッケージを絞る")]
    [InlineData("    ignore:", "    exclude-paths: [\"tools\"]\n    ignore:", "nuget: exclude-paths は監視対象を減らす")]
    [InlineData("open-pull-requests-limit: 10", "open-pull-requests-limit: 0", "nuget: open-pull-requests-limit: 0 は通常の更新を止める")]
    [InlineData("        exclude-patterns:\n          - \"Ext.*\"\n", "", "nuget: グループ all が Ext.* を除いていない")]
    [InlineData("    cooldown:\n      default-days: 14\n", "", "github-actions: cooldown の default-days が 7〜90 日でない")]
    [InlineData("default-days: 7", "default-days: 91", "nuget: cooldown の default-days が 7〜90 日でない")]
    [InlineData("default-days: 7", "default-days: 6", "nuget: cooldown の default-days が 7〜90 日でない")]
    [InlineData("      default-days: 7\n", "", "nuget: cooldown の default-days が 7〜90 日でない")]
    [InlineData("semver-major-days: 30", "semver-patch-days: 1", "nuget: cooldown の semver-patch-days が 7〜90 日でない")]
    [InlineData("semver-major-days: 30", "include: [\"Ext.*\"]", "nuget: cooldown の include は待機しないパッケージを作る")]
    [InlineData("semver-major-days: 30", "exclude: [\"Ext.*\"]", "nuget: cooldown の exclude は待機しないパッケージを作る")]
    [InlineData("\"github-actions\"", "\"docker\"", "github-actions の / が監視対象にない")]
    public void 検査が違反を検出できること(string oldText, string newText, string expected)
    {
        // ソースは CRLF でも LF でもチェックアウトされ得るので、置換の前にそろえる
        var sample = SampleConfig.Replace("\r\n", "\n");
        sample.Should().Contain(oldText, "置換の対象が無いと、正しい設定を検査して空振りする");

        Violations(sample.Replace(oldText, newText), SampleProjects, SamplePackages).Should().Contain(expected);
    }

    [Fact]
    public void dependabot_ymlがすべてのプロジェクトを監視しセキュリティ更新を妨げないこと()
    {
        var projects = ProjectDirectories();
        projects.Should().Contain("/ICCardManager/src/ICCardManager", "csproj の走査が空振りしていないこと");

        Violations(File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "dependabot.yml")), projects, ReferencedPackages())
            .Should().BeEmpty("違反があると、脆弱性の修正の PR が作られないことに気付けない（開発者ガイド §5.7）");
    }

    /// <summary>ソリューション配下の csproj があるディレクトリ（リポジトリのルートからの <c>/</c> 始まりのパス）。</summary>
    private static List<string> ProjectDirectories()
        => Directory.EnumerateFiles(TestPaths.GetSolutionRoot(), "*.csproj", SearchOption.AllDirectories)
            .Select(f => Path.GetDirectoryName(f)!.Substring(RepositoryRoot.Length).Replace('\\', '/'))
            .Where(d => !d.Split('/').Any(s => s is "bin" or "obj" or "node_modules" || s.StartsWith(".", StringComparison.Ordinal)))
            .Distinct()
            .ToList();

    /// <summary>
    /// すべての csproj の PackageReference（同じパッケージがプロジェクトごとに現れる）。
    /// 版が X.Y.Z の形でないもの（プレリリース・範囲・子要素での指定）は載せない。<c>ignore</c> に書いたときだけ
    /// 「どの csproj も参照していない」の違反になり、無関係なパッケージの書き方では赤にならない。
    /// </summary>
    private static List<(string Name, Version Version)> ReferencedPackages()
        => ProjectDirectories()
            .SelectMany(d => Directory.EnumerateFiles(RepositoryRoot + d, "*.csproj"))
            .SelectMany(f => XDocument.Load(f).Descendants().Where(e => e.Name.LocalName == "PackageReference"))
            .Select(e => (Name: (string?)e.Attribute("Include"), Version: Version.TryParse((string?)e.Attribute("Version"), out var v) ? v : null))
            .Where(p => p.Name != null && p.Version != null)
            .Select(p => (p.Name!, p.Version!))
            .ToList();

    private static List<string> Violations(
        string yaml, IReadOnlyCollection<string> projects, IReadOnlyCollection<(string Name, Version Version)> packages)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        var root = (YamlMappingNode)stream.Documents.Single().RootNode;
        var lines = yaml.Replace("\r\n", "\n").Split('\n');
        var violations = new List<string>();

        var entries = Items(root, "updates").Cast<YamlMappingNode>()
            .Select(e => (Ecosystem: Text(Child(e, "package-ecosystem")), Entry: e)).ToList();

        // ワイルドカードは展開せず文字どおりに比べる（対象を読んで分かる形に限る）
        var nugetDirectories = entries.Where(e => e.Ecosystem == "nuget").SelectMany(e => DirectoriesOf(e.Entry)).ToList();
        violations.AddRange(projects.Except(nugetDirectories).Select(d => $"{d} が監視対象にない"));
        violations.AddRange(nugetDirectories.Distinct().Except(projects).Select(d => $"{d} に csproj が無い"));
        violations.AddRange(nugetDirectories.GroupBy(d => d).Where(g => g.Count() > 1).Select(g => $"{g.Key} が重複している"));

        if (!entries.Any(e => e.Ecosystem == "github-actions" && DirectoriesOf(e.Entry).Contains("/")))
        {
            violations.Add("github-actions の / が監視対象にない");
        }

        foreach (var (ecosystem, entry) in entries)
        {
            if (Child(entry, "target-branch") != null)
            {
                violations.Add($"{ecosystem}: target-branch はセキュリティ更新に設定が効かなくなる");
            }

            if (Child(entry, "allow") != null)
            {
                violations.Add($"{ecosystem}: allow は監視対象のパッケージを絞る");
            }

            if (Child(entry, "exclude-paths") != null)
            {
                violations.Add($"{ecosystem}: exclude-paths は監視対象を減らす");
            }

            if (Text(Child(entry, "open-pull-requests-limit")) == "0")
            {
                violations.Add($"{ecosystem}: open-pull-requests-limit: 0 は通常の更新を止める");
            }

            violations.AddRange(CooldownViolations(entry).Select(v => $"{ecosystem}: cooldown の {v}"));
            violations.AddRange(OverlappingGroups(entry).Select(v => $"{ecosystem}: {v}"));

            foreach (var ignore in Items(entry, "ignore").Cast<YamlMappingNode>())
            {
                violations.AddRange(IgnoreViolations(ignore, lines, ecosystem == "nuget" ? packages : null));
            }
        }

        return violations;
    }

    /// <summary>公開直後の版を取り込む指定（Issue #2510）。種類別の日数は <c>default-days</c> より優先される。</summary>
    private static IEnumerable<string> CooldownViolations(YamlMappingNode entry)
    {
        var cooldown = Child(entry, "cooldown") as YamlMappingNode ?? new YamlMappingNode();

        foreach (var key in new[] { "default-days", "semver-major-days", "semver-minor-days", "semver-patch-days" })
        {
            var days = Child(cooldown, key);
            if (days == null && key != "default-days")
            {
                continue;
            }

            if (!int.TryParse(Text(days), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                || value < MinimumCooldownDays || value > MaximumCooldownDays)
            {
                yield return $"{key} が {MinimumCooldownDays}〜{MaximumCooldownDays} 日でない";
            }
        }

        foreach (var key in new[] { "include", "exclude" }.Where(k => Child(cooldown, k) != null))
        {
            yield return $"{key} は待機しないパッケージを作る";
        }
    }

    /// <summary>
    /// 名前で絞ったグループのパッケージは、ほかのグループの <c>exclude-patterns</c> で除く。NuGet の更新プログラム
    /// （dependabot-core の GroupUpdateAllVersionsHandler）は全グループを独立に処理するため、重なると PR が二重に作られる。
    /// </summary>
    private static IEnumerable<string> OverlappingGroups(YamlMappingNode entry)
    {
        var groups = (Child(entry, "groups") as YamlMappingNode)?.Children
            .Select(g => (Name: Text(g.Key), Node: (YamlMappingNode)g.Value)).ToList() ?? new();

        // patterns の無いグループは「すべて」に一致する
        return from all in groups.Where(g => Child(g.Node, "patterns") == null)
               from named in groups.Where(g => g.Name != all.Name && AppliesTo(g.Node) == AppliesTo(all.Node))
               from pattern in Items(named.Node, "patterns").Select(Text)
               where !Items(all.Node, "exclude-patterns").Select(Text).Contains(pattern)
               select $"グループ {all.Name} が {pattern} を除いていない";
    }

    /// <summary>グループの対象（通常の更新かセキュリティ更新か）。省略時は通常の更新。</summary>
    private static string AppliesTo(YamlMappingNode group)
        => Child(group, "applies-to") is { } node ? Text(node) : "version-updates";

    private static IEnumerable<string> IgnoreViolations(
        YamlMappingNode ignore, string[] lines, IReadOnlyCollection<(string Name, Version Version)>? packages)
    {
        var name = Text(Child(ignore, "dependency-name"));
        if (name.Length == 0 || name.Contains("*"))
        {
            yield return $"{name}: 名前にワイルドカードを使っている";
        }

        if (Child(ignore, "update-types") != null)
        {
            yield return $"{name}: update-types を使っている";
        }

        var versions = Items(ignore, "versions").Select(Text).ToList();
        if (versions.Count == 0)
        {
            yield return $"{name}: 版の範囲（versions）が無い";
        }
        else if (versions.Any(v => !Regex.IsMatch(v, @"^>= [1-9][0-9]*\.[0-9]+\.[0-9]+$")))
        {
            yield return $"{name}: 版の範囲が下限付き（>= X.Y.Z、X は 1 以上）でない";
        }
        else if (packages != null)
        {
            // 現在の版を含む範囲は、そのパッケージの更新を（脆弱性の修正も含めて）すべて止める
            var used = packages.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Select(p => p.Version).ToList();
            if (used.Count == 0)
            {
                yield return $"{name}: どの csproj も参照していない";
            }
            else if (versions.Any(v => Version.Parse(v.Substring(3)) <= used.Max()))
            {
                yield return $"{name}: 版の範囲が現在の版 {used.Max()} を含む";
            }
        }

        // Start.Line は 1 始まりなので、直前の行の添字は Line - 2
        var previous = (int)ignore.Start.Line - 2;
        if (previous < 0 || !lines[previous].TrimStart().StartsWith("#", StringComparison.Ordinal))
        {
            yield return $"{name}: 直前の行に理由のコメントが無い";
        }
    }

    private static IEnumerable<string> DirectoriesOf(YamlMappingNode entry)
        => Items(entry, "directories").Select(Text).Concat(Child(entry, "directory") is { } d ? new[] { Text(d) } : Array.Empty<string>());

    private static IEnumerable<YamlNode> Items(YamlMappingNode map, string key)
        => Child(map, key) is { } node ? (YamlSequenceNode)node : Enumerable.Empty<YamlNode>();

    private static YamlNode? Child(YamlMappingNode map, string key)
        => map.Children.Where(c => c.Key is YamlScalarNode k && k.Value == key).Select(c => c.Value).FirstOrDefault();

    private static string Text(YamlNode? node) => (node as YamlScalarNode)?.Value ?? string.Empty;
}
