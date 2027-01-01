using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace ICCardManager.Tests.Tools
{
    /// <summary>
    /// マニュアルの変換スクリプト（<c>docs/manual/convert-to-docx.ps1</c> / <c>convert-to-pdf.ps1</c>）の検査（Issue #2241）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 変換対象の一覧を 2 つのスクリプトがそれぞれ持っていた頃、概要版の docx を自動生成へ切り替えた際（Issue #1489）に
    /// PDF 側の入力だけが手作業時代の「ユーザーマニュアル概要版（修正版）.docx」のまま残った。入力が無いことは
    /// スキップ扱い（終了コード 0）だったため、インストーラーのビルドは「PDF変換完了」と表示し、
    /// 概要版の PDF は作られないまま古い PDF が同梱されていた。加えて <c>convert-to-pdf.ps1</c> は BOM の無い UTF-8 で、
    /// Windows PowerShell 5.1 では構文解析に失敗して 1 件も変換しなかった。
    /// </para>
    /// <para>
    /// 一覧は <c>manual-targets.ps1</c> の <c>Get-ManualTargets</c> へ寄せ、.md / .docx / .pdf の名前を 1 か所で導出する。
    /// ここでは ①一覧が実リポジトリのマニュアルと一致すること、②両スクリプトが一覧を読み込み、自前の一覧を持たないこと、
    /// ③PDF 変換が docx 側の出力を入力として解決すること、④入力が無いことをエラーとして返すこと、を表明する。
    /// ③④は Word を起動する前に決まる経路で確かめる（CI の windows-latest には Word が無い）。
    /// </para>
    /// </remarks>
    [Trait("Category", "Unit")]
    public class ManualConversionScriptTests : IDisposable
    {
        private static string ManualDir =>
            Path.Combine(PowerShellScriptRunner.RepositoryRoot, "ICCardManager", "docs", "manual");

        private static string TargetsScriptPath => Path.Combine(ManualDir, "manual-targets.ps1");

        private static readonly string[] ConversionScripts = { "convert-to-docx.ps1", "convert-to-pdf.ps1" };

        /// <summary>convert-to-pdf.ps1 が Word を起動する直前に出す行の先頭。これが出ていなければ Word を起動していない。</summary>
        private const string WordLaunchMarker = "[準備] Microsoft Word";

        private readonly string _tempDir;

        public ManualConversionScriptTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "manual-conversion-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }

        // ── 対象一覧 ─────────────────────────────────

        [Fact]
        public void 対象一覧_マニュアルのmdをすべて含み_実在しないmdを含まない()
        {
            var targets = LoadTargets();

            var expected = Directory.GetFiles(ManualDir, "*.md")
                .Select(Path.GetFileName)
                .Where(n => !string.Equals(n, "README.md", StringComparison.OrdinalIgnoreCase))
                .ToList();

            expected.Should().NotBeEmpty();
            targets.Select(t => t.Markdown).Should().BeEquivalentTo(expected,
                "マニュアルを追加したら変換対象にも載せること（載せないと docx も PDF も作られない）");
        }

        [Fact]
        public void 対象一覧_PDFの入力はdocxの出力と同じ名前で_mdと同じ基底名を持つ()
        {
            var targets = LoadTargets();

            targets.Should().NotBeEmpty();
            foreach (var t in targets)
            {
                Path.GetFileNameWithoutExtension(t.Docx).Should().Be(Path.GetFileNameWithoutExtension(t.Markdown), t.Key);
                Path.GetFileNameWithoutExtension(t.Pdf).Should().Be(Path.GetFileNameWithoutExtension(t.Markdown), t.Key);
            }

            // Issue #2241 の当事者: 概要版の PDF は docx 側が書き出す「ユーザーマニュアル概要版.docx」から作る
            var summary = targets.Single(t => t.Key == "user-summary");
            summary.Docx.Should().Be("ユーザーマニュアル概要版.docx");
            summary.Pdf.Should().Be("ユーザーマニュアル概要版.pdf");
        }

        [Fact]
        public void 対象一覧_キーは重複しない()
        {
            var keys = LoadTargets().Select(t => t.Key).ToList();

            keys.Should().OnlyHaveUniqueItems();
        }

        [Theory]
        [InlineData("convert-to-docx.ps1")]
        [InlineData("convert-to-pdf.ps1")]
        public void 変換スクリプト_Targetの候補は対象一覧のキーとallに一致する(string scriptName)
        {
            var text = File.ReadAllText(Path.Combine(ManualDir, scriptName));
            var match = Regex.Match(text, @"\[ValidateSet\((?<values>[^)]*)\)\]\s*\[string\]\$Target");
            match.Success.Should().BeTrue($"{scriptName} に -Target の ValidateSet があること");

            var values = Regex.Matches(match.Groups["values"].Value, "\"(?<v>[^\"]+)\"")
                .Cast<Match>().Select(m => m.Groups["v"].Value).ToList();

            values.Should().BeEquivalentTo(new[] { "all" }.Concat(LoadTargets().Select(t => t.Key)),
                "ValidateSet は定数しか書けないので一覧から導出できない。一覧を変えたら両スクリプトの候補も直すこと");
        }

        // ── 一覧の一元化（静的検査）─────────────────────────────────

        [Theory]
        [InlineData("convert-to-docx.ps1")]
        [InlineData("convert-to-pdf.ps1")]
        public void 変換スクリプト_対象一覧を読み込み_マニュアルのファイル名を自前で持たない(string scriptName)
        {
            var path = Path.Combine(ManualDir, scriptName);
            var strings = StringLiterals(path);

            // 正しい形の存在: 共通の一覧を読み込んで使う
            strings.Should().Contain("manual-targets.ps1");
            File.ReadAllText(path).Should().Contain("Get-ManualTargets");

            // 禁止された形の不在: マニュアルの .md / .docx / .pdf のファイル名を文字列で書く
            ManualFileNames(strings).Should().BeEmpty($"{scriptName} がマニュアルのファイル名を自前で持つと、もう一方と食い違い得る");
        }

        [Fact]
        public void バッチファイル_変換はps1へ委譲し_一覧を持たず_ASCIIだけで書かれている()
        {
            var bytes = File.ReadAllBytes(Path.Combine(ManualDir, "convert-to-docx.bat"));
            var text = Encoding.ASCII.GetString(bytes);

            bytes.Should().OnlyContain(b => b < 0x80,
                "cmd.exe はバッチファイル中の多バイト文字で読み取り位置がずれ、後続の行を誤って実行する");

            // 正しい形の存在: ps1 を起動する（shift で %0 が動くので、先に保存したフォルダーから組み立てる）
            text.Should().Contain("convert-to-docx.ps1");
            text.Should().Contain("set \"SCRIPT_DIR=%~dp0\"");

            // 禁止された形の不在: マニュアルのファイル名・pandoc の直接呼び出し（＝もう 1 つの一覧と変換手順）
            Regex.Matches(text, @"[^\s""]+\.(?:md|docx|pdf)\b").Cast<Match>().Select(m => m.Value)
                .Should().BeEmpty("バッチファイルが一覧を持つと、ps1 側の変更に取り残される");
            text.Should().NotMatchRegex(@"(?im)^\s*pandoc\b");
        }

        [Fact]
        public void 静的検査_自前の一覧を持つ旧形式を検出し_コメントとテンプレート名は数えない()
        {
            // 修正前の convert-to-pdf.ps1 の形。検査ロジック自体を既知のサンプルで固定する（#1786）
            var sample = Path.Combine(_tempDir, "legacy.ps1");
            File.WriteAllText(sample,
                "# 旧: \"ユーザーマニュアル概要版（修正版）.docx\" はコメントなので数えない\n" +
                "$Manuals = @(\n    @{\n        Key = \"user-summary\"\n" +
                "        Input = \"ユーザーマニュアル概要版（修正版）.docx\"  # Issue #1489\n" +
                "        Output = 'ユーザーマニュアル概要版.pdf'\n    }\n)\n" +
                "$Ref = \"reference-summary.docx\"\n",
                new UTF8Encoding(true));

            ManualFileNames(StringLiterals(sample))
                .Should().Equal("ユーザーマニュアル概要版（修正版）.docx", "ユーザーマニュアル概要版.pdf");
        }

        [Fact]
        public void 変換に使うスクリプトは_日本語を含むならBOM付きUTF8で保存されている()
        {
            var scripts = Directory.GetFiles(ManualDir, "*.ps1");
            scripts.Should().Contain(p => Path.GetFileName(p) == "manual-targets.ps1");

            var withoutBom = scripts
                .Where(p =>
                {
                    var bytes = File.ReadAllBytes(p);
                    var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                    return !hasBom && bytes.Any(b => b >= 0x80);
                })
                .Select(Path.GetFileName)
                .ToList();

            withoutBom.Should().BeEmpty(
                "Windows PowerShell 5.1 は BOM の無い .ps1 をシステムの既定コードページ（CP932）で読み、日本語を含むと構文解析に失敗する");
        }

        [Fact]
        public void 変換に使うスクリプトは_WindowsPowerShell51で構文エラーなく読める()
        {
            var scripts = Directory.GetFiles(ManualDir, "*.ps1");
            scripts.Should().Contain(p => Path.GetFileName(p) == "convert-to-pdf.ps1");

            var errors = scripts
                .Select(p => new { Name = Path.GetFileName(p), Count = ParseErrorCount(p) })
                .Where(r => r.Count != 0)
                .Select(r => $"{r.Name}: {r.Count} 件")
                .ToList();

            errors.Should().BeEmpty("インストーラーのビルド（build-installer.ps1）は Windows PowerShell 5.1 からも呼ばれる");
        }

        // ── PDF 変換の入力解決（Word を起動する前に決まる経路）─────────────────────────────────

        [Fact]
        public void PDF変換_概要版のdocxがありPDFが新しい_docx側の出力を入力として解決しスキップする()
        {
            CopyPdfScriptToTemp();
            Touch("ユーザーマニュアル概要版.docx", new DateTime(2026, 10, 1, 9, 0, 0));
            Touch("ユーザーマニュアル概要版.pdf", new DateTime(2026, 10, 1, 10, 0, 0));

            var result = RunPdfScript("-Target", "user-summary");

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            result.StdOut.Should().Contain("変更なし", "入力の docx を見つけたうえで、PDF が最新なのでスキップすること");
            result.StdOut.Should().NotContain("見つかりません");
            result.StdOut.Should().NotContain(WordLaunchMarker, "変換対象が無いときは Word を起動しない");
        }

        [Fact]
        public void PDF変換_全マニュアルのdocxがありPDFが新しい_すべてスキップして終了コード0()
        {
            CopyPdfScriptToTemp();
            var targets = LoadTargets();
            foreach (var t in targets)
            {
                Touch(t.Docx, new DateTime(2026, 10, 1, 9, 0, 0));
                Touch(t.Pdf, new DateTime(2026, 10, 1, 10, 0, 0));
            }

            var result = RunPdfScript();

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            result.StdOut.Should().Contain($"スキップ: {targets.Count} 件");
            result.StdOut.Should().NotContain(WordLaunchMarker);
        }

        [Fact]
        public void PDF変換_変換元のdocxが無い_エラーとして終了コード1を返し実行すべき手順を示す()
        {
            CopyPdfScriptToTemp();

            var result = RunPdfScript("-Target", "user-summary");

            result.ExitCode.Should().Be(1, "入力が無いことを成功扱いにすると、PDF が作られないことに誰も気付かない");
            result.StdOut.Should().Contain("ユーザーマニュアル概要版.docx");
            result.StdOut.Should().Contain(@".\convert-to-docx.ps1 -Target user-summary");
            result.StdOut.Should().Contain("エラー: 1 件");
            result.StdOut.Should().NotContain(WordLaunchMarker, "変換できるものが無いときは Word を起動しない");
        }

        /// <summary>
        /// 成功しても終了コードを明示すること。<c>&amp;</c> で呼んだ側の <c>$LASTEXITCODE</c> に直前のコマンドの値が残ると、
        /// build-installer.ps1 は docx 変換の失敗の直後に、成功した PDF 変換を失敗と表示する（コードレビューで検出）。
        /// </summary>
        [Fact]
        public void PDF変換_直前のコマンドが失敗していても_成功したら終了コード0を返す()
        {
            CopyPdfScriptToTemp();
            Touch("ユーザーマニュアル概要版.docx", new DateTime(2026, 10, 1, 9, 0, 0));
            Touch("ユーザーマニュアル概要版.pdf", new DateTime(2026, 10, 1, 10, 0, 0));

            var script = PowerShellScriptRunner.SingleQuote(Path.Combine(_tempDir, "convert-to-pdf.ps1"));
            var result = PowerShellScriptRunner.RunCommand(
                "cmd /c exit 1\n" +
                "& " + script + " -Target user-summary\n" +
                "exit $LASTEXITCODE");

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            result.StdOut.Should().Contain("変更なし");
        }

        [Fact]
        public void PDF変換_一部のdocxだけが無い_無いものだけをエラーに数える()
        {
            CopyPdfScriptToTemp();
            var targets = LoadTargets();
            foreach (var t in targets.Where(t => t.Key != "user-summary"))
            {
                Touch(t.Docx, new DateTime(2026, 10, 1, 9, 0, 0));
                Touch(t.Pdf, new DateTime(2026, 10, 1, 10, 0, 0));
            }

            var result = RunPdfScript();

            result.ExitCode.Should().Be(1);
            result.StdOut.Should().Contain($"スキップ: {targets.Count - 1} 件");
            result.StdOut.Should().Contain("エラー: 1 件");
            result.StdOut.Should().Contain(@".\convert-to-docx.ps1 -Target user-summary");
        }

        // ── インストーラーへの同梱（Issue #2386）─────────────────────────────────

        /// <summary>
        /// 変換対象のうちインストーラーに同梱しないもののキー。開発者ガイドは開発者向けで、職員・庶務担当者・IT 担当者には配らない。
        /// </summary>
        private static readonly string[] NotBundledKeys = { "dev" };

        /// <summary>
        /// 変換対象のうち配布するマニュアルは、.md / .docx / .pdf のすべてが <c>{app}\Docs</c> へ同梱されていること。
        /// かんたん導入ガイドは変換対象にあり、管理者マニュアルから「別紙」として案内されるのに同梱されておらず、
        /// インストール後に庶務担当者がたどり着けなかった（Issue #2386）。
        /// </summary>
        [Fact]
        public void インストーラー_配布するマニュアルはmdとdocxとpdfのすべてがDocsへ同梱されている()
        {
            var bundled = BundledManualEntries(File.ReadAllText(InstallerScriptPath));
            var expected = LoadTargets()
                .Where(t => !NotBundledKeys.Contains(t.Key))
                .SelectMany(t => new[] { t.Markdown, t.Docx, t.Pdf })
                .ToList();

            expected.Should().Contain("かんたん導入ガイド.md", "Issue #2386 の当事者が配布対象に数えられていること");
            bundled.Select(e => e.FileName).Should().BeEquivalentTo(expected,
                "変換対象のうち配布するマニュアルは 3 形式とも同梱し、変換対象に無いものや配布しないものは同梱しないこと");
        }

        [Fact]
        public void インストーラー_同梱しないのは開発者ガイドだけ()
        {
            LoadTargets().Where(t => NotBundledKeys.Contains(t.Key)).Select(t => t.Markdown)
                .Should().Equal(new[] { "開発者ガイド.md" }, "同梱しないマニュアルを増やすときは、ここで理由とともに明示すること");
        }

        /// <summary>
        /// .pdf は Word が無い環境のビルドでは作られないので、無ければ飛ばす。.md / .docx は必ずあるはずなので、
        /// 無ければビルドを止める（飛ばすと、変換の失敗に気付かないまま欠けたインストーラーを配る）。
        /// </summary>
        [Fact]
        public void インストーラー_同梱するマニュアルは_pdfだけが無ければ飛ばす指定になっている()
        {
            var bundled = BundledManualEntries(File.ReadAllText(InstallerScriptPath));

            bundled.Should().NotBeEmpty();
            foreach (var entry in bundled)
            {
                var skips = entry.Flags.Contains("skipifsourcedoesntexist");
                skips.Should().Be(entry.FileName.EndsWith(".pdf", StringComparison.Ordinal), entry.FileName);
                entry.Flags.Should().Contain("ignoreversion", entry.FileName);
            }
        }

        [Fact]
        public void 静的検査_同梱物の抽出はFilesセクションのdocs_manualの行だけを数え_コメント行は数えない()
        {
            // 検査ロジック自体を既知のサンプルで固定する（#1786）
            const string sample =
                "[Files]\r\n" +
                "Source: \"..\\publish\\app.exe\"; DestDir: \"{app}\"; Flags: ignoreversion\r\n" +
                "; Source: \"..\\docs\\manual\\コメント.md\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion\r\n" +
                "Source: \"..\\docs\\manual\\管理者マニュアル.md\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion\r\n" +
                "Source: \"..\\docs\\manual\\管理者マニュアル.pdf\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion skipifsourcedoesntexist\r\n" +
                "\r\n" +
                "[Icons]\r\n" +
                "Source: \"..\\docs\\manual\\別セクション.md\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion\r\n";

            var entries = BundledManualEntries(sample);

            entries.Select(e => e.FileName).Should().Equal("管理者マニュアル.md", "管理者マニュアル.pdf");
            entries[0].Flags.Should().Equal("ignoreversion");
            entries[1].Flags.Should().Equal("ignoreversion", "skipifsourcedoesntexist");
            ParseManualFileLines(sample).Unparsed.Should().BeEmpty();
        }

        /// <summary>
        /// 形に合わない行を読み飛ばすと、そこで同梱したマニュアル（例: 開発者ガイド）が No.15 の検査から漏れる。
        /// </summary>
        [Fact]
        public void インストーラー_マニュアルに関わるFilesの行はすべて検査の形に合う()
        {
            var parsed = ParseManualFileLines(File.ReadAllText(InstallerScriptPath));

            parsed.Entries.Should().NotBeEmpty();
            parsed.Unparsed.Should().BeEmpty(
                "docs\\manual のファイルや {app}\\Docs へ置く行は Source・DestDir・Flags の 3 属性だけ・ワイルドカードなしで書くこと（形に合わない行は同梱物の検査から漏れる）");
        }

        [Fact]
        public void 静的検査_形に合わないマニュアルの行を読み飛ばさずに報告する()
        {
            // 検査ロジック自体を既知のサンプルで固定する（#1786）
            const string sample =
                "[Files]\r\n" +
                "Source: \"..\\docs\\manual\\開発者ガイド.md\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion; Components: docs\r\n" +
                "DestDir: \"{app}\\Docs\"; Source: \"..\\docs\\manual\\開発者ガイド.docx\"; Flags: ignoreversion\r\n" +
                "source: \"..\\docs\\manual\\開発者ガイド.pdf\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion\r\n" +
                "Source: \"..\\docs\\manual\\*.md\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion\r\n" +
                "Source: \"..\\docs\\manual\\開発者ガイド.md\"; DestDir: \"{app}\\Docs\\dev\"; Flags: ignoreversion\r\n" +
                "Source: \"..\\docs\\other\\開発者ガイド.md\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion\r\n" +
                "Source: \"..\\publish\\app.exe\"; DestDir: \"{app}\"; Flags: ignoreversion\r\n" +
                "#ifdef BundleQuickstart\r\n" +
                "Source: \"..\\docs\\manual\\かんたん導入ガイド.md\"; DestDir: \"{app}\\Docs\"; Flags: ignoreversion\r\n" +
                "#endif\r\n" +
                "[Setup]\r\n" +
                "#define Outside \"[Files] の外のプリプロセッサの行は対象外\"\r\n";

            var parsed = ParseManualFileLines(sample);

            parsed.Entries.Select(e => e.FileName).Should().Equal(new[] { "かんたん導入ガイド.md" },
                "#ifdef の中の行も形に合えば読むが、囲んだプリプロセッサの行は報告される");
            parsed.Unparsed.Should().HaveCount(8,
                "属性の追加・順序の入れ替え・小文字の Source・ワイルドカード・Docs の下位フォルダー・docs\\manual 以外からの Docs への配置、" +
                "[Files] の中のプリプロセッサの行（#ifdef・#endif）は形に合わないので報告する（Docs と無関係な行・[Files] の外の行は対象外）");
            parsed.Unparsed.Should().Contain(new[] { "#ifdef BundleQuickstart", "#endif" });
        }

        // ── ヘルパー ─────────────────────────────────

        private static string InstallerScriptPath =>
            Path.Combine(PowerShellScriptRunner.RepositoryRoot, "ICCardManager", "installer", "ICCardManager.iss");

        /// <summary>
        /// .iss の [Files] セクションから、<c>..\docs\manual\</c> のファイルを <c>{app}\Docs</c> へ置く行を取り出す。
        /// コメント行（<c>;</c> で始まる行）と他のセクションの行は数えない。
        /// </summary>
        private static IReadOnlyList<(string FileName, IReadOnlyList<string> Flags)> BundledManualEntries(string issText) =>
            ParseManualFileLines(issText).Entries;

        /// <summary>
        /// .iss の [Files] セクションのうち、マニュアルに関わる行（Source に <c>docs\manual</c> を含むか、
        /// DestDir が <c>{app}\Docs</c> の行）を読み、検査の形（<c>Source: "..\docs\manual\名前"; DestDir: "{app}\Docs"; Flags: …</c>、
        /// ワイルドカードなし・他の属性なし）に合う行と、合わない行を分けて返す。合わない行を読み飛ばすと、
        /// 属性を足した・順序を変えた・ワイルドカードにした行で同梱したマニュアルが検査から漏れる（コードレビューで検出）。
        /// </summary>
        private static (IReadOnlyList<(string FileName, IReadOnlyList<string> Flags)> Entries, IReadOnlyList<string> Unparsed)
            ParseManualFileLines(string issText)
        {
            var entries = new List<(string FileName, IReadOnlyList<string> Flags)>();
            var unparsed = new List<string>();
            var inFiles = false;
            foreach (var rawLine in issText.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("[", StringComparison.Ordinal))
                {
                    inFiles = string.Equals(line, "[Files]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inFiles || line.StartsWith(";", StringComparison.Ordinal))
                {
                    continue;
                }

                // プリプロセッサの行（#if / #ifdef 等）は、囲んだ行を条件付きの同梱にする。条件を評価しないまま
                // 無条件の同梱として数えないよう、[Files] の中にあれば形に合わない行として報告する（コードレビューで検出）
                if (line.StartsWith("#", StringComparison.Ordinal))
                {
                    unparsed.Add(line);
                    continue;
                }

                var relevant = line.IndexOf(@"docs\manual", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf(@"{app}\Docs", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!relevant)
                {
                    continue;
                }

                var match = Regex.Match(line,
                    @"^Source:\s*""\.\.\\docs\\manual\\(?<name>[^""\\*?]+)"";\s*DestDir:\s*""\{app\}\\Docs"";\s*Flags:\s*(?<flags>[^;""]*)$");
                if (match.Success)
                {
                    var flags = match.Groups["flags"].Value
                        .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    entries.Add((match.Groups["name"].Value, flags));
                }
                else
                {
                    unparsed.Add(line);
                }
            }

            return (entries, unparsed);
        }

        private static IReadOnlyList<ManualTarget> LoadTargets()
        {
            var result = PowerShellScriptRunner.RunCommand(
                ". " + PowerShellScriptRunner.SingleQuote(TargetsScriptPath) + "\n" +
                "ConvertTo-Json -Compress -InputObject @(Get-ManualTargets)");

            result.ExitCode.Should().Be(0, result.StdErr);
            using var doc = JsonDocument.Parse(result.StdOut);
            return doc.RootElement.EnumerateArray()
                .Select(e => new ManualTarget(
                    e.GetProperty("Key").GetString()!,
                    e.GetProperty("Markdown").GetString()!,
                    e.GetProperty("Docx").GetString()!,
                    e.GetProperty("Pdf").GetString()!))
                .ToList();
        }

        [Theory]
        [InlineData("echo pdf> \"%~1\\%~n2.pdf\"", 0)]
        [InlineData("exit /b 3", 1)]
        [InlineData("exit /b 0", 1)]   // soffice は失敗しても終了コード 0 を返すことがある
        public void PDF変換_LibreOfficeで変換し_新しいPDFができたときだけ成功とする(string sofficeBody, int expectedExitCode)
        {
            CopyPdfScriptToTemp();
            Touch("ユーザーマニュアル概要版.docx", new DateTime(2026, 10, 1, 9, 0, 0));
            Touch("ユーザーマニュアル概要版.pdf", new DateTime(2026, 9, 1, 9, 0, 0)); // 以前の版の PDF
            var soffice = WriteFakeSoffice(sofficeBody);

            var result = RunPdfScript("-Target", "user-summary", "-Force", "-SofficePath", soffice);

            result.ExitCode.Should().Be(expectedExitCode, result.StdOut + result.StdErr);
            result.StdOut.Should().NotContain(WordLaunchMarker);
            if (expectedExitCode != 0)
            {
                File.Exists(Path.Combine(_tempDir, "ユーザーマニュアル概要版.pdf")).Should().BeFalse("以前の版の PDF を残すと、古いマニュアルがインストーラーに入る");
            }
        }

        [Fact]
        public void PDF変換_LibreOfficeには専用のプロファイルで_日本語フォントへの置き換えを渡し_終わったら消す()
        {
            CopyPdfScriptToTemp();
            Touch("ユーザーマニュアル概要版.docx", new DateTime(2026, 10, 1, 9, 0, 0));
            // プロファイルの場所（-env:UserInstallation=file:///…）は cmd の引数では = で分かれ、PROFILE に入る
            var soffice = WriteFakeSoffice(
                "set PROFILE=%PROFILE:file:///=%\r\n" +
                "echo %PROFILE%> \"%~dp0profile.txt\"\r\n" +
                "copy \"%PROFILE:/=\\%\\user\\registrymodifications.xcu\" \"%~dp0used.xcu\" > nul\r\n" +
                "echo pdf> \"%~1\\%~n2.pdf\"");

            var result = RunPdfScript("-Target", "user-summary", "-SofficePath", soffice);

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            var pairs = System.Xml.Linq.XDocument.Load(Path.Combine(_tempDir, "used.xcu")).Descendants("node")
                .Select(n => string.Join("→", n.Elements("prop").Take(2).Select(p => p.Value))).ToList();
            pairs.Should().Contain(new[] { "游明朝→Yu Gothic", "ＭＳ 明朝→Yu Gothic", "Aptos→Segoe UI" },
                "ひな形が指定するフォントは CI の Windows に無く、置き換えないと中国語・韓国語のフォントで代用される");
            Directory.Exists(File.ReadAllText(Path.Combine(_tempDir, "profile.txt")).Trim()).Should().BeFalse("一時プロファイルを残さない");
        }

        [Fact]
        public void PDF変換_消せない古いPDFが残っているとき_変換に成功したと数えない()
        {
            CopyPdfScriptToTemp();
            Touch("ユーザーマニュアル概要版.docx", new DateTime(2026, 10, 1, 9, 0, 0));
            Touch("ユーザーマニュアル概要版.pdf", new DateTime(2026, 9, 1, 9, 0, 0));
            var soffice = WriteFakeSoffice("exit /b 0");

            ScriptResult result;
            using (File.Open(Path.Combine(_tempDir, "ユーザーマニュアル概要版.pdf"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                result = RunPdfScript("-Target", "user-summary", "-Force", "-SofficePath", soffice);
            }

            result.ExitCode.Should().Be(1, result.StdOut + result.StdErr);
            result.StdOut.Should().Contain("変換: 0 件");
        }

        // ── docx の後処理と pandoc への受け渡し（Issue #2506）─────────────────────────────────

        private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        /// <summary>
        /// 定義の無い段落スタイル（pandoc の Compact 等）が残ると、LibreOffice は表のセルの中身を表の外へ出した PDF を作る。
        /// </summary>
        [Fact]
        public void docx変換_使っている段落スタイルに定義が無ければ_標準スタイルを継ぐ定義を補う()
        {
            var output = RunDocxConversion(
                "<w:p><w:pPr><w:pStyle w:val=\"Compact\"/></w:pPr></w:p><w:p><w:pPr><w:pStyle w:val=\"Compact\"/></w:pPr></w:p>" +
                "<w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr></w:p>");

            System.Xml.Linq.XNamespace w = WordNamespace;
            using var archive = ZipFile.OpenRead(output);
            using var stream = archive.GetEntry("word/styles.xml")!.Open();
            var styles = System.Xml.Linq.XDocument.Load(stream).Root!.Elements(w + "style").ToList();
            styles.Select(x => x.Attribute(w + "styleId")!.Value).Should().Equal(
                new[] { "a", "Heading1", "Compact" }, "定義のあるものは変えず、無いものを 1 回だけ足す");
            styles[2].Attribute(w + "type")!.Value.Should().Be("paragraph");
            styles[2].Element(w + "basedOn")!.Attribute(w + "val")!.Value.Should().Be("a", "Word での見た目（標準スタイル）を変えない");
        }

        [Fact]
        public void docx変換_表の行はページの境目で分けない指定になる()
        {
            var output = RunDocxConversion(
                "<w:tbl><w:tblPr/><w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc/></w:tr><w:tr><w:tc/></w:tr></w:tbl>");

            System.Xml.Linq.XNamespace w = WordNamespace;
            using var archive = ZipFile.OpenRead(output);
            using var stream = archive.GetEntry("word/document.xml")!.Open();
            System.Xml.Linq.XDocument.Load(stream).Descendants(w + "tr")
                .Select(tr => string.Join(",", tr.Elements().First().Elements().Select(e => e.Name.LocalName)))
                .Should().Equal("cantSplit,tblHeader", "cantSplit");
        }

        [Fact]
        public void docx変換_版を差し込んだ本文の日本語を_化けさせずにpandocへ渡す()
        {
            RunDocxConversion("<w:p/>", "-Version 9.8.7");

            File.ReadAllText(Path.Combine(_tempDir, "stdin.txt"), Encoding.UTF8).Should().Contain("**バージョン**: 9.8.7",
                "Windows PowerShell 5.1 の既定では、パイプで渡した日本語が ? になる")
                .And.Contain("本文の日本語");
        }

        /// <summary>
        /// 管理者マニュアルを、pandoc の代役（標準入力を保存し、用意した docx を出力先へ写す）で変換する。
        /// </summary>
        private string RunDocxConversion(string body, string extraArguments = "")
        {
            foreach (var name in new[] { "convert-to-docx.ps1", "manual-targets.ps1" })
            {
                File.Copy(Path.Combine(ManualDir, name), Path.Combine(_tempDir, name));
            }
            File.WriteAllText(Path.Combine(_tempDir, "管理者マニュアル.md"), "**バージョン**: 1.0.0\n\n本文の日本語\n", new UTF8Encoding(false));
            using (var archive = ZipFile.Open(Path.Combine(_tempDir, "sample.docx"), ZipArchiveMode.Create))
            {
                AddEntry(archive, "word/document.xml", "<w:document xmlns:w=\"" + WordNamespace + "\"><w:body>" + body + "</w:body></w:document>");
                AddEntry(archive, "word/styles.xml", "<w:styles xmlns:w=\"" + WordNamespace + "\">" +
                    "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"a\"/><w:style w:type=\"paragraph\" w:styleId=\"Heading1\"/></w:styles>");
            }
            var bin = Path.Combine(_tempDir, "bin");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "pandoc.cmd"),
                "@echo off\r\nif \"%~1\"==\"-\" powershell -NoProfile -Command \"$o = [IO.File]::Create('%~dp0..\\stdin.txt'); [Console]::OpenStandardInput().CopyTo($o); $o.Close()\"\r\n" +
                "if \"%~2\"==\"-o\" copy /y \"%~dp0..\\sample.docx\" \"%~3\" > nul\r\nexit /b 0\r\n", new UTF8Encoding(false));

            var result = PowerShellScriptRunner.RunCommand(
                "$env:PATH = " + PowerShellScriptRunner.SingleQuote(bin) + " + ';' + $env:PATH\n" +
                "& " + PowerShellScriptRunner.SingleQuote(Path.Combine(_tempDir, "convert-to-docx.ps1")) + " -Target admin -Force " + extraArguments + "\n" +
                "exit $LASTEXITCODE");

            result.ExitCode.Should().Be(0, result.StdOut + result.StdErr);
            return Path.Combine(_tempDir, "管理者マニュアル.docx");
        }

        private static void AddEntry(ZipArchive archive, string name, string content)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        /// <summary>
        /// soffice の代役。<c>-env:UserInstallation=URL --headless --norestore --convert-to pdf --outdir フォルダー docx</c> を受け、
        /// プロファイルの URL を PROFILE、出力先を 1 番目・docx を 2 番目の引数にして <paramref name="body"/> を実行する。
        /// </summary>
        private string WriteFakeSoffice(string body)
        {
            var path = Path.Combine(_tempDir, "soffice.cmd");
            File.WriteAllText(path, "@echo off\r\nset PROFILE=%~2\r\ncall :main %8 %9\r\nexit /b %ERRORLEVEL%\r\n:main\r\n" + body + "\r\n", new UTF8Encoding(false));
            return path;
        }

        private void CopyPdfScriptToTemp()
        {
            foreach (var name in new[] { "convert-to-pdf.ps1", "manual-targets.ps1" })
            {
                File.Copy(Path.Combine(ManualDir, name), Path.Combine(_tempDir, name));
            }
        }

        private void Touch(string fileName, DateTime lastWriteTime)
        {
            var path = Path.Combine(_tempDir, fileName);
            File.WriteAllText(path, "dummy", new UTF8Encoding(false));
            File.SetLastWriteTime(path, lastWriteTime);
        }

        private ScriptResult RunPdfScript(params string[] args)
        {
            var script = PowerShellScriptRunner.SingleQuote(Path.Combine(_tempDir, "convert-to-pdf.ps1"));
            return PowerShellScriptRunner.RunCommand(
                "& " + script + " " + string.Join(" ", args.Select(QuoteArgument)) + "\n" +
                "exit $LASTEXITCODE");
        }

        /// <summary>
        /// 引数を PowerShell のコマンド文字列へ埋め込む。<c>-Target</c> のようなパラメーター名を引用符で囲むと
        /// 位置引数の文字列として渡ってしまうので、<c>-</c> で始まる語はそのまま置く。
        /// </summary>
        private static string QuoteArgument(string arg) =>
            Regex.IsMatch(arg, @"^-[A-Za-z]+$") ? arg : PowerShellScriptRunner.SingleQuote(arg);

        /// <summary>
        /// スクリプト中の文字列リテラル（展開可能な文字列を含む）を、PowerShell 自身の構文解析器で取り出す。
        /// コメントを正規表現で剥がすと文字列中の <c>#</c> で検査範囲が黙って縮むため、自前では解析しない。
        /// </summary>
        private static IReadOnlyList<string> StringLiterals(string scriptPath)
        {
            var result = PowerShellScriptRunner.RunCommand(
                "$tokens = $null; $errors = $null\n" +
                "[void][System.Management.Automation.Language.Parser]::ParseFile(" +
                PowerShellScriptRunner.SingleQuote(scriptPath) + ", [ref]$tokens, [ref]$errors)\n" +
                "ConvertTo-Json -Compress -InputObject @($tokens | Where-Object { $_ -is [System.Management.Automation.Language.StringToken] } | ForEach-Object { $_.Value })");

            result.ExitCode.Should().Be(0, result.StdErr);
            using var doc = JsonDocument.Parse(result.StdOut);
            return doc.RootElement.EnumerateArray().Select(e => e.GetString()!).ToList();
        }

        /// <summary>マニュアルのファイル名に当たる文字列（テンプレートの <c>reference*.docx</c> は除く）。</summary>
        private static IReadOnlyList<string> ManualFileNames(IEnumerable<string> strings) =>
            strings
                .Where(v => Regex.IsMatch(v, @"\.(?:md|docx|pdf)$"))
                .Where(v => !Regex.IsMatch(v, @"^reference[\w-]*\.docx$"))
                .ToList();

        private static int ParseErrorCount(string scriptPath)
        {
            var result = PowerShellScriptRunner.RunCommand(
                "$tokens = $null; $errors = $null\n" +
                "[void][System.Management.Automation.Language.Parser]::ParseFile(" +
                PowerShellScriptRunner.SingleQuote(scriptPath) + ", [ref]$tokens, [ref]$errors)\n" +
                "$errors.Count");

            result.ExitCode.Should().Be(0, result.StdErr);
            return int.Parse(result.StdOut.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        }

        private sealed class ManualTarget
        {
            public ManualTarget(string key, string markdown, string docx, string pdf)
            {
                Key = key;
                Markdown = markdown;
                Docx = docx;
                Pdf = pdf;
            }

            public string Key { get; }
            public string Markdown { get; }
            public string Docx { get; }
            public string Pdf { get; }
        }
    }
}
