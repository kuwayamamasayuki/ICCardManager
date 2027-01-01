# ICCardManager 配布手順書

## 概要

本ドキュメントでは、ICCardManager の配布用インストーラーの作成手順と、エンドユーザーへの配布方法について説明します。

## ビルド環境要件

### 開発マシン
- Windows 10/11 (64-bit)
- .NET SDK（.NET Framework 4.8対応版）または Visual Studio 2022
- [Inno Setup 6](https://jrsoftware.org/isinfo.php)（インストーラー作成用。**6.7.0 以降**。古い版では `.iss` の版の検査でコンパイルが止まる。Issue #2261）

### ビルドコマンド

```bash
# プロジェクトディレクトリに移動
cd src/ICCardManager

# リリースビルド（配布用）
dotnet publish -c Release
```

### ビルドオプションの説明

| オプション | 説明 |
|-----------|------|
| `-c Release` | リリース構成でビルド（最適化有効、PDBなし） |

## 出力ファイル構成

ビルド成功後、以下のファイルが `bin/Release/net48/publish/` に生成されます：

```
publish/
├── ICCardManager.exe          # メイン実行ファイル
├── *.dll                      # 依存ライブラリ
├── appsettings.json           # 設定ファイル
├── x86/                       # 32bit ネイティブDLL
│   └── SQLite.Interop.dll
└── Resources/
    ├── Sounds/
    │   ├── error.wav          # エラー音
    │   ├── lend.wav           # 貸出音
    │   ├── return.wav         # 返却音
    │   └── warning.wav        # 警告音
    └── Templates/
        ├── 物品出納簿テンプレート（企業会計部局）.xlsx  # 月次帳票テンプレート（企業会計部局）
        └── 物品出納簿テンプレート（市長事務部局）.xlsx  # 月次帳票テンプレート（市長事務部局）
```

### ファイルサイズの目安

| ファイル | サイズ目安 |
|----------|-----------|
| ICCardManager.exe | 約 1 MB |
| 依存DLL合計 | 約 15-20 MB |
| Resources/ 合計 | 約 100 KB |
| インストーラー | 約 10 MB |

> **注記**: .NET Framework 4.8はWindows 10/11にプリインストールされているため、
> 配布先のPCに追加のランタイムインストールは通常不要です。

## インストーラーの作成

> **配布するインストーラーは `release.yml` が GitHub Actions で作ります**（Issue #2506。下記「リリース手順」）。以下は、手元で動作を確かめるための作り方です。手元で作ったものは配布しません（来歴の証明が付かないため）。

### 前提条件

- [Inno Setup 6](https://jrsoftware.org/isinfo.php)（**6.7.0 以降**。古い版では `.iss` の版の検査でコンパイルが止まる。Issue #2261）がインストールされていること
- [pandoc](https://pandoc.org/) と Microsoft Word（マニュアルの変換用）。無いとき・変換に失敗したときは、インストーラーを作らずに止まる（以前の版のマニュアルを同梱しないため）。マニュアルが最新でなくてよい動作確認では、以前に変換した .docx があれば `-SkipManuals` を付けて変換を省ける

### 作成手順

#### PowerShellスクリプトを使用（推奨）

```powershell
# installerディレクトリに移動
cd installer

# インストーラーをビルド（アプリケーションのビルドも含む）
.\build-installer.ps1

# または、ビルド済みのpublishフォルダを使用する場合
.\build-installer.ps1 -SkipBuild

# マニュアルを変換しない場合（動作確認用。手元に残っている .docx / .pdf がそのまま入る）
.\build-installer.ps1 -SkipManuals

# バージョンを明示的に指定する場合
.\build-installer.ps1 -Version "1.0.7"
```

#### バッチファイルを使用

```cmd
cd installer
build-installer.bat
```

### 出力ファイル

```
installer/output/ICCardManager_Setup_1.0.7.exe
```

> **注記**: バージョン番号は `src/ICCardManager/ICCardManager.csproj` の `<Version>` タグから自動取得されます。

### インストーラーの構成内容

インストーラーには以下が含まれます：

| 内容 | 説明 |
|------|------|
| アプリケーション本体 | ICCardManager.exe と依存DLL |
| サウンドファイル | Resources/Sounds/ 配下のWAVファイル |
| テンプレートファイル | Resources/Templates/物品出納簿テンプレート（企業会計部局）.xlsx、物品出納簿テンプレート（市長事務部局）.xlsx |
| ドキュメント | 利用者向けのマニュアル（`docs/manual` の変換対象のうち開発者ガイドを除くもの）を .md・.docx・.pdf で `{app}\Docs` へ同梱（PDF は生成済みのときだけ。同梱する対象の正は `installer/ICCardManager.iss`） |
| アイコン | アプリケーションアイコン（app.ico） |

## インストール手順（エンドユーザー向け）

### 動作環境

- **OS**: Windows 10/11 (64-bit)
- **ICカードリーダー**: Sony PaSoRi（RC-S300/RC-S380等）
- **.NET Framework**: 4.8（Windows 10/11にプリインストール済み）
- **ストレージ**: 100MB以上の空き容量

### インストール手順

1. 配布されたインストーラー（`ICCardManager_Setup_x.x.x.exe`）を実行
2. 「WindowsによってPCが保護されました」と表示された場合は「詳細情報」→「実行」をクリック
3. 画面の指示に従ってインストール
4. インストール完了後、デスクトップのショートカットまたはスタートメニューからアプリを起動

### インストール先フォルダ

| 種類 | パス |
|------|------|
| プログラム | `C:\Program Files\ICCardManager\` |
| データベース・設定 | `C:\ProgramData\ICCardManager\` |
| バックアップ | `C:\ProgramData\ICCardManager\backup\` |
| ログ | `C:\ProgramData\ICCardManager\Logs\` |

### 初回起動時の注意

- **データベース**: 初回起動時に `C:\ProgramData\ICCardManager\iccard.db` が自動作成されます

### 作成されるショートカット

インストーラーにより以下のショートカットが自動作成されます：

- **スタートメニュー**: 「交通系ICカード管理システム：ピッすい」グループ
  - アプリケーション本体
  - ドキュメントフォルダ
  - アンインストール
- **デスクトップ**: アプリケーションショートカット（オプション）

## アンインストール

### 手順

1. 「設定」→「アプリ」→「交通系ICカード管理システム：ピッすい」を選択
2. 「アンインストール」をクリック
3. アンインストール完了時にデータ削除オプションが表示されます
   - **すべて削除**: データベース、バックアップ、ログをすべて削除
   - **データのみ残す**: バックアップとログは削除、データベースは残す
   - **何も削除しない**: ユーザーデータをすべて残す

> **注記**: アンインストール後に再インストールする場合、「何も削除しない」を選択すると既存のデータを引き継げます。

## トラブルシューティング

### 起動しない場合

1. **アンチウイルスソフトの確認**
   - 一部のアンチウイルスソフトが誤検知する場合があります
   - 除外設定に `C:\Program Files\ICCardManager\` を追加してください

2. **管理者権限での実行**
   - ICカードリーダーへのアクセスに管理者権限が必要な場合があります
   - 右クリック→「管理者として実行」を試してください

### 帳票出力でエラーが発生する場合

1. **テンプレートファイルの確認**
   - `C:\Program Files\ICCardManager\Resources\Templates\物品出納簿テンプレート（企業会計部局）.xlsx`・`物品出納簿テンプレート（市長事務部局）.xlsx` の 2 ファイルが存在するか確認

2. **出力先フォルダのアクセス権限**
   - 出力先フォルダに書き込み権限があるか確認

### ICカードリーダーが認識されない場合

1. **ドライバの確認**
   - Sony PaSoRiの最新ドライバがインストールされているか確認
   - デバイスマネージャーでICカードリーダーが認識されているか確認

2. **他のアプリケーションとの競合**
   - FeliCaポートソフトウェアなど、他のICカード関連アプリを終了

## バージョン管理

### バージョン番号の規則

`vX.Y.Z` 形式を使用:
- **X**: メジャーバージョン（大きな機能追加・変更）
- **Y**: マイナーバージョン（機能追加・改善）
- **Z**: パッチバージョン（バグ修正）

### バージョン管理ファイル

バージョン番号は以下のファイルで一元管理されます：

| ファイル | 用途 |
|----------|------|
| `src/ICCardManager/ICCardManager.csproj` | アプリケーションバージョン（Version, FileVersion, AssemblyVersion） |
| `installer/ICCardManager.iss` | インストーラーバージョン（csprojから自動取得） |

### 更新履歴の管理

リリースごとに以下を記録:
- バージョン番号
- リリース日
- 変更内容の概要
- 既知の問題（あれば）

更新履歴は `README.md` の「更新履歴」セクションに記載します。

## リリース手順

リリースは2つのフェーズに分けて実施します。

### Phase 1: ソース更新（Claude Code / WSL）

以下の作業はClaude Code（WSL環境）から実行できます。

1. `src/ICCardManager/ICCardManager.csproj` の `<Version>`、`<FileVersion>`、`<AssemblyVersion>` を更新
2. `README.md` の「更新履歴」セクションに新バージョンのエントリを追加
3. マニュアル `.md` ファイルの `**バージョン**: X.Y.Z` 行を更新（GitHub閲覧用）
4. コミット・プッシュ → PR → mainにマージ

### Phase 2: ビルドと公開

5. `release.yml`・`tools/install-build-tools.ps1`・マニュアルの変換スクリプトを変えた後の最初のリリースでは、タグを打つ前に main で試走する: `gh workflow run release.yml --ref main`（Release は作られない）
6. `pwsh.exe -File ./tools/publish-release.ps1 -Version X.Y.Z` を実行する。次をまとめて行う
   1. タグを作成してプッシュする
   2. `release.yml` が ZIP・インストーラー・SBOM（部品の一覧 `ICCardManager_X.Y.Z.cdx.json`。Issue #2507）・`SHA256SUMS.txt` を作り、来歴の証明を付け、**下書き**の Release に添付するのを待つ
   3. Release 本文をそろえ、添付ファイルの SHA-256 と来歴の証明を検証する
   4. 公開する
7. Release ページに「Immutable」と表示されていることを確かめる

> **公開は最後に 1 回だけ（Issue #2505）**: 公開した Release の添付ファイルとタグは変更できない（GitHub の immutable releases）。GitHub の画面の「Publish release」で先に公開しない。途中で止まったら、原因を直して `-SkipTag` を付けて再実行する。公開後に誤りが見つかったら、版を上げて出し直す。
>
> **GitHub CLI は新しい版が要る（Issue #2506）**: 来歴の証明を検証する `gh attestation verify` を使う。古い gh（Ubuntu 標準のパッケージなど）では、タグを打つ前に止まる。[公式の配布元](https://cli.github.com/)から入れ直す。
>
> **手元でビルドしたものに差し替えない**: 来歴の証明が一致せず、公開の前に止まる。
>
> 受け取った側の照合手順は IT担当者ガイド §8.6

> **補足**: `build-installer.ps1` は `.csproj` からバージョンを自動取得し、
> マニュアルの `.docx` に正しいバージョンを注入します（`-Force -Version` オプション）。
> マニュアル `.md` のバージョン文字列が未更新でも、`.docx` には正しいバージョンが反映されます。

## セキュリティに関する注意

- データベース（`iccard.db`）には個人情報（職員名、ICカードIDm）が含まれます
- `C:\ProgramData\ICCardManager\` フォルダへの適切なアクセス制御を行ってください
- バックアップファイルも同様に管理してください

---

*このドキュメントは ICCardManager Issue #30 の一部として作成され、Issue #421 でインストーラー対応に更新されました。*
