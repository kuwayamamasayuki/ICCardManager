# ICCardManager - 交通系ICカード管理システム：ピッすい

複数の交通系ICカード（はやかけん、nimoca、SUGOCA等）を複数職員でシェア利用する際の出納記録を管理するWindowsデスクトップアプリケーションです。

![メイン画面](docs/screenshots/main.png)

## 主な機能

| 機能 | 説明 |
|------|------|
| 🎫 **貸出・返却管理** | 職員証タッチ → 交通系ICカードタッチで簡単操作 |
| 📊 **物品出納簿自動生成** | 月次帳票をExcel形式で出力 |
| 🔍 **利用履歴照会** | 過去の利用記録を検索・閲覧 |
| ⚡ **30秒ルール** | 誤操作時に30秒以内の再タッチで取消可能 |
| 🚌 **バス利用対応** | バス停名の手入力・オートコンプリート |
| ♿ **アクセシビリティ** | 音・色・アイコン・テキストの多重通知 |

### スクリーンショット

<details>
<summary>貸出・返却画面</summary>

| 貸出時 | 返却時 |
|--------|--------|
| ![貸出](docs/screenshots/lend.png) | ![返却](docs/screenshots/return.png) |

</details>

<details>
<summary>各種管理画面</summary>

| 履歴照会 | 交通系ICカード管理 | 職員管理 |
|----------|------------|----------|
| ![履歴](docs/screenshots/history.png) | ![カード](docs/screenshots/card.png) | ![職員](docs/screenshots/staff.png) |

</details>

## 動作環境

### ハードウェア要件

| 項目 | 要件 |
|------|------|
| OS | Windows 10/11 |
| CPU | x86/x64プロセッサ |
| メモリ | 4GB以上 |
| ストレージ | 100MB以上の空き容量 |
| ICカードリーダー | Sony PaSoRi (RC-S300/RC-S380等) |

### ソフトウェア要件

| 項目 | 要件 |
|------|------|
| .NET Framework | 4.8（通常Windows 10/11にプリインストール済み） |
| PaSoRiドライバ | [ソニー公式サイト](https://www.sony.co.jp/Products/felica/consumer/support/download/)よりダウンロード |
| Excel | 出力ファイルの閲覧に必要 |

> **Note**: インターネット非接続環境で動作します。クラウドサービスは利用しません。

## セットアップ

### インストール手順

1. 配布されたインストーラー（`ICCardManager_Setup_x.x.x.exe`）を実行
2. 画面の指示に従ってインストール
3. インストール完了後、デスクトップのショートカットまたはスタートメニューからアプリを起動

> **Note**: インストール先はデフォルトで `C:\Program Files\ICCardManager\` になります。

### 初回起動時の注意

- **Windows SmartScreen警告**: インストーラー実行時に「詳細情報」→「実行」をクリック
- **データベース**: 初回起動時に `C:\ProgramData\ICCardManager\iccard.db` が自動作成されます

### 初期設定

1. **職員の登録**: メイン画面の「職員管理」ボタン（F2）から職員証を登録
2. **交通系ICカードの登録**: メイン画面の「交通系ICカード管理」ボタン（F3）から交通系ICカードを登録
3. **残額警告の設定**: メイン画面の「設定」ボタン（F5）から警告閾値を設定（デフォルト: 10,000円）

## 使い方

### 基本的な操作フロー

```
┌─────────────┐     ┌─────────────┐     ┌─────────────┐
│  職員証     │ ──> │ 交通系ICカード│ ──> │  処理完了   │
│  タッチ     │     │  タッチ     │     │  (貸出/返却)│
└─────────────┘     └─────────────┘     └─────────────┘
     ↑                                        │
     └────────────────────────────────────────┘
                    60秒でタイムアウト
```

### 貸出・返却の判定

| 状態 | 操作結果 |
|------|----------|
| カードが未貸出 | → 貸出処理 |
| カードが貸出中 | → 返却処理（利用履歴を記録） |

### 30秒ルール（誤操作防止）

30秒以内に同じカードを再タッチすると、直前の操作を取り消せます。

| 直前の操作 | 再タッチ結果 |
|------------|--------------|
| 貸出 | → 貸出取消（返却） |
| 返却 | → 返却取消（再貸出） |

### 画面説明

| 画面 | 機能 |
|------|------|
| メイン画面 | 貸出・返却操作、状態表示 |
| 履歴照会 | 期間・カード・職員で絞り込み検索 |
| 交通系ICカード管理 | 交通系ICカードの登録・編集・削除 |
| 職員管理 | 職員の登録・編集・削除 |
| 帳票出力 | 月次物品出納簿の生成 |
| 設定 | 文字サイズ、残額警告、バックアップ設定 |

### 月次帳票（物品出納簿）

1. 「帳票出力」ボタンをクリック
2. 対象月とカードを選択
3. 「出力」ボタンでExcelファイルを生成

## 開発者向け情報

### 技術スタック

| カテゴリ | 技術 | バージョン |
|----------|------|------------|
| 言語 | C# | 10 |
| フレームワーク | .NET Framework | 4.8 |
| UI | WPF | - |
| アーキテクチャ | MVVM | - |
| データベース | SQLite | 3.x |
| ICカード | FelicaLib.DotNet | 1.2.x |
| Excel出力 | ClosedXML | 0.105.x |
| MVVMツールキット | CommunityToolkit.Mvvm | 8.x |

### ディレクトリ構成

```
ICCardManager/
├── src/
│   └── ICCardManager/
│       ├── Views/           # XAML (View層)
│       ├── ViewModels/      # ViewModel層
│       ├── Models/          # エンティティ
│       ├── Services/        # ビジネスロジック
│       ├── Data/            # データアクセス層
│       └── Resources/       # リソースファイル
├── tests/
│   └── ICCardManager.Tests/ # 単体テスト
└── docs/                    # 設計書
```

### ビルドコマンド

```bash
# 開発ビルド
dotnet build

# リリースビルド（配布用）
dotnet publish src/ICCardManager/ICCardManager.csproj -c Release

# 出力先: src/ICCardManager/bin/Release/net48/
```

### インストーラーのビルド

手元で動作を確かめるためのインストーラーを作成できます。配布するインストーラーは、リリース時に GitHub Actions が作ります（`docs/DISTRIBUTION.md`）。

#### 前提条件

- [Inno Setup 6](https://jrsoftware.org/isinfo.php)（**6.7.0 以降**。古い版では `.iss` の版の検査でコンパイルが止まる。Issue #2261）がインストールされていること
- [pandoc](https://pandoc.org/) と Microsoft Word（マニュアルの変換用）がインストールされていること。無いときはインストーラーを作らずに止まる（マニュアルが最新でなくてよい動作確認では、以前に変換した .docx があれば `-SkipManuals` を付けて変換を省ける）

#### ビルド手順

```powershell
# PowerShellスクリプトを使用（推奨）
cd installer
.\build-installer.ps1

# または、バッチファイルを使用
.\build-installer.bat

# ビルド済みのpublishフォルダを使用する場合
.\build-installer.ps1 -SkipBuild

# バージョンを指定する場合
.\build-installer.ps1 -Version "1.3.0"
```

#### 出力ファイル

```
installer/output/ICCardManager_Setup_1.0.0.exe
```

### テスト実行

```bash
# 全テスト実行
dotnet test

# 詳細ログ付き
dotnet test --logger "console;verbosity=detailed"

# 特定のテストクラスのみ
dotnet test --filter "FullyQualifiedName~SummaryGeneratorTests"
```

### 開発用設定

開発時の注意事項は [CLAUDE.md](CLAUDE.md) を参照してください。

## ドキュメント

| ドキュメント | 説明 |
|--------------|------|
| [設計書一式](docs/design/) | システム設計書（概要、DB、画面、機能、クラス、シーケンス図） |
| [ユーザーマニュアル](docs/manual/ユーザーマニュアル.md) | 一般ユーザー向け操作マニュアル |
| [管理者マニュアル](docs/manual/管理者マニュアル.md) | システム管理者向けマニュアル |
| [開発者ガイド](docs/manual/開発者ガイド.md) | 開発・運用・保守向けガイド |
| [配布手順書](docs/DISTRIBUTION.md) | ビルド・配布手順 |
| [更新履歴](CHANGELOG.md) | 全バージョンの変更内容 |

## トラブルシューティング

<details>
<summary>ICカードリーダーが認識されない</summary>

1. PaSoRiドライバが正しくインストールされているか確認
2. デバイスマネージャーでICカードリーダーが認識されているか確認
3. 他のICカード関連アプリ（FeliCaポートソフトウェア等）を終了

</details>

<details>
<summary>アプリケーションが起動しない</summary>

1. インストーラーを使用して再インストール
2. アンチウイルスソフトの除外設定にインストールフォルダを追加
3. 右クリック → 「管理者として実行」を試行

</details>

<details>
<summary>帳票出力でエラーが発生する</summary>

1. インストールフォルダ内の `Resources/Templates/物品出納簿テンプレート（企業会計部局）.xlsx`・`物品出納簿テンプレート（市長事務部局）.xlsx` の 2 ファイルが存在するか確認
2. 出力先フォルダに書き込み権限があるか確認

</details>

<details>
<summary>アンインストール方法</summary>

1. 「設定」→「アプリ」→「交通系ICカード管理システム：ピッすい」を選択
2. 「アンインストール」をクリック
3. アンインストール完了時に、ユーザーデータ・バックアップ・ログの削除を選択可能

</details>

## ライセンス

[MIT License](LICENSE)

## 更新履歴

最新バージョン: **v2.16.0** (2026-11-17)

過去の更新履歴は [CHANGELOG.md](CHANGELOG.md) を参照してください。
