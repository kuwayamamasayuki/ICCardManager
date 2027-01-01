---
description: "ICCardManagerのリリース手順を実行する。バージョンバンプ、ビルド、インストーラー作成、GitHub Release公開を含む。使い方: /release X.Y.Z"
user-invocable: true
---

# リリース手順

## 引数
- `/release X.Y.Z` のようにバージョン番号が渡された場合、そのバージョンで手順を実行する
- バージョン番号が省略された場合、ユーザーに確認してから実行する

## 前提条件
- リリース対象のPRがすべて `main` にマージ済み
- 作業ディレクトリ: `/mnt/d/OneDrive/交通系/src/ICCardManager`
- **PowerShell 7 (`pwsh.exe`) を使用すること**（`powershell.exe` は5.1なので不可）
- WSL2から呼ぶ際、`-File` の引数は必ず `./` 付きで指定すること（例: `./tools/release.ps1`）

## リリース前のセキュリティチェック（Issue #1272）

Phase 1 を開始する前に、依存パッケージの既知 CVE を必ず確認する。

```bash
# 作業ディレクトリ: ICCardManager
"/mnt/c/Program Files/dotnet/dotnet.exe" restore --locked-mode && pwsh.exe -File ./tools/check-vulnerable-packages.ps1; echo "終了コード: $?"
```

### 判定基準
| 結果 | 対応 |
|------|------|
| 終了コード 0（既知の脆弱性を持つパッケージはありません） | リリース続行 |
| 終了コード 2（判定できない）、または復元の失敗（スキャンは実行されない） | **リリース保留**。表示された理由（復元・nuget.org への接続等）を直して再実行する |
| Critical / High 検出 | **リリース保留**。修正版にアップグレードしてから再開（[開発者ガイド §5.7](../../../ICCardManager/docs/manual/開発者ガイド.md) 参照） |
| Moderate / Low 検出 | リリースノートに記載、計画的対応 |

CVE スキャンの詳細プロセスは `docs/manual/開発者ガイド.md` §5.7 を参照。

## 自動リリース（推奨）

### 1コマンドリリース
```bash
pwsh.exe -File ./tools/release.ps1 -Version X.Y.Z
```
- Phase 1: バージョンバンプ → PR作成 → CIチェック待ち → squashマージ → main最新化
  - CI の完了は最大 30 分待つ。失敗・時間切れのときはマージせずに止まるので、CI の成功後に表示されたコマンドでマージし、Phase 2 だけを実行する（CI の成功は main のルールセットの条件。Issue #2502）
- Phase 2: タグ → インストーラービルド → 下書きの GitHub Release を更新（リリースノート+exe+SHA256SUMS.txt）→ 添付ファイルの照合 → 公開
  - **公開した Release は変更できない**（添付ファイルとタグ。Issue #2505）。リカバリ（`-SkipTag` / `-SkipBuild`）は下書きの間だけ使える。公開後の誤りは版を上げて出し直す
- `-DryRun` でCHANGELOG生成と差分プレビューのみ
- `-Force` でタグ作成時の確認プロンプトをスキップ

### 個別実行（リカバリ時）
```bash
# Phase 1 だけ（-NoMerge で手動マージにもできる）
pwsh.exe -File ./tools/bump-version.ps1 -NewVersion X.Y.Z

# Phase 2 だけ（-SkipTag / -SkipBuild で途中再開可能）
pwsh.exe -File ./tools/publish-release.ps1 -Version X.Y.Z [-SkipTag] [-SkipBuild]
```

### リカバリ例
```bash
# タグは済み、ビルドからやり直し
pwsh.exe -File ./tools/publish-release.ps1 -Version X.Y.Z -SkipTag

# ビルドも済み、リリースアップロードだけ
pwsh.exe -File ./tools/publish-release.ps1 -Version X.Y.Z -SkipTag -SkipBuild
```

## 手動リリース（参考）

### 1. Version Bump（ブランチ上で実施、mainへの直接コミット禁止）
```bash
git checkout main && git pull
git checkout -b chore/bump-version-X.Y.Z
```

更新対象ファイル:
- `src/ICCardManager/ICCardManager.csproj` — `<Version>`, `<FileVersion>`, `<AssemblyVersion>`
- `README.md` — 最新バージョン行
- `CHANGELOG.md` — 新セクション追加
- `docs/manual/ユーザーマニュアル.md` — Version string + 最終更新日
- `docs/manual/管理者マニュアル.md` — Version string + 最終更新日
- `docs/manual/IT担当者ガイド.md` — Version string + 最終更新日
- `docs/manual/かんたん導入ガイド.md` — Version string + 最終更新日（Issue #1462）
- `docs/manual/はじめに.md` — Version string + 最終更新日（Issue #1462）
- `docs/manual/ユーザーマニュアル概要版.md` — Version string + 最終更新日（Issue #1462）
- `docs/manual/開発者ガイド.md` — Version string + 最終更新日（日付付き形式「YYYY年M月D日」）。**構造変更が含まれる場合**は加えて §2.5「アーキテクチャの発展」も更新（Issue #1472 対策、下記）

コミット → プッシュ → PR作成 → マージ。

### 2. Tag & Build
```bash
git checkout main && git pull
git tag vX.Y.Z
git push origin vX.Y.Z
```

インストーラービルド:
```bash
pwsh.exe -ExecutionPolicy Bypass -File ./installer/build-installer.ps1 -Version X.Y.Z
```

### 3. GitHub Release
```bash
gh release edit vX.Y.Z --notes-file <本文のファイル>   # stdin（--notes-file -）では渡さない
gh release view vX.Y.Z --json body -q '.body | length'   # 0 でないことを確かめる
gh release upload vX.Y.Z "installer/output/ICCardManager_Setup_X.Y.Z.exe" --clobber
```
手作業でアップロードすると、`SHA256SUMS.txt` にインストーラーの行が無く、本文にもハッシュが載らない。最後に `pwsh.exe -File ./tools/publish-release.ps1 -Version X.Y.Z -SkipTag -SkipBuild` を実行して揃え、公開する（下記「SHA-256」）。GitHub の画面の「Publish release」で先に公開しないこと

## 補足
- `build-installer.ps1` はクリーンビルド、dotnet publish、マニュアル変換(-NoMermaid)、Inno Setupを一括実行
- `release.yml` GitHub Action は `v*` タグpushで、ZIP を添付した Release を**下書きで**自動作成（公開は `publish-release.ps1`）
- `release.yml` を変更した後は、タグを打つ前に main で試走できる（`gh workflow run release.yml --ref main`）。試走は復元〜テスト〜発行〜ZIP 作成〜アーティファクトへの受け渡しまで（`build-release` ジョブ）で、GitHub Release は作らない（Issue #2116）
- `release.yml` は、ビルドの `build-release`（読み取りだけ）と Release を作る `create-release`（書き込み）の 2 ジョブ（Issue #2504）。`create-release` だけが失敗したときは Actions の「Re-run failed jobs」で作り直せる（成果物の保持は 7 日）
- 順序: Version bump PR → マージ → Tag → Build → GitHub Release（下書き → 照合 → 公開）

## 開発者ガイド §2.5「アーキテクチャの発展」の更新（Issue #1472 対策）

構造変更は `docs/manual/開発者ガイド.md` §2.5 へ同じリリースで反映する。反映しないと章タイトルのバージョン上限だけが古いまま残るため、リリース時に以下を確認する。

### チェック手順

1. 今回のリリースに **構造変更** が含まれるかを判定する。「構造変更」とは以下のいずれか:
   - クラス・サービスの分割／統合（例: `LendingService` のヘルパー抽出 #1283、`CsvImportService` の再分割 #1284）
   - 新しい横断規約の導入（例: `ConfigureAwait(false)` 規約 #1287）
   - 新しいヘルパー基盤の追加（例: `MigrationHelpers` #1285）
   - 新規 Value Object・インターフェース階層の追加
   - **バグ修正・UI 微調整・テスト追加のみであれば §2.5 更新は不要**

2. 構造変更が含まれる場合、`docs/manual/開発者ガイド.md` の以下 2 箇所を更新する:
   - **§2.2 末尾の「refactor 履歴」blockquote**: 上限バージョンを今回のリリース版に伸長し、代表的な Issue 番号を 1〜2 件追記
   - **§2.5 章タイトル**: 「アーキテクチャの発展（v2.5.0〜vX.Y.Z）」の上限バージョンを更新し、本文導入も同様に伸長
   - **§2.5 配下のサブセクション**: 構造変更ごとに `#### 2.5.N <タイトル>（#Issue、vX.Y.Z）` を追加

3. 文書を `bump-version.ps1` が PR 本文に列挙する `## 更新ファイル` （手動リリースなら本 SKILL §1）に従って同一バージョン PR でコミットする。

### 文面の参考スタイル

```markdown
#### 2.5.N <短い見出し>（#1234、vX.Y.Z）

<1〜2 文の概要>。

| <表 or 箇条書きで詳細> |
```

末尾に「`public` API は不変」「既存テスト全件 pass」「新規テスト N 件追加」のいずれかを明記すると、読者がリスク評価しやすい。

## Gotchas
- **PowerShell バージョン**: `pwsh.exe`（7系）を使用。`powershell.exe`（5.1）では構文エラーになる
- **WSL2 パス**: スクリプト呼び出しは `./tools/release.ps1` 形式で。bare path だと Windows 側で解決できない
- **タグ重複**: 失敗リトライ時、タグ `vX.Y.Z` が既に存在する場合は `-SkipTag` で既存タグをスキップ
- **ISCC.exe パス**: `settings.local.json` の許可パスと実際のインストール先が一致していること
- **リリースノートの本文（Issue #2246）**: `publish-release.ps1` は本文を一時ファイルで `gh release edit --notes-file` へ渡し、`gh release view --json body` で読み戻して内容を照合する（本文を組み立てられるかはタグを打つ前に確かめる）。**終了コードは成功の根拠にしない**（stdin で渡していた頃は本文が届かず、gh は空の本文を終了コード 0 で受け付けて v2.9.5〜v2.11.0 の本文が空のまま残った）。照合に失敗したら一時ファイル（`installer/output/release-notes-X.Y.Z.md`）が残るので、原因を直して `-SkipTag -SkipBuild` で再実行する。手作業で直す場合も、本文を設定したら `gh release view vX.Y.Z --json body -q '.body | length'` で 0 でないことを確かめる
- **SHA-256（Issue #2268）**: `release.yml` が ZIP の行だけの `SHA256SUMS.txt` を Release に添付し、`publish-release.ps1` がそれを取得してインストーラーの行を加え、`--clobber` で上書きアップロードしてから、本文（「SHA-256（改ざんの確認）」欄）に載せる（アップロードの失敗で本文と添付が食い違わないよう、アップロードが先）。Release の存在ではなく `SHA256SUMS.txt` の添付が済むまで待つ（`-ReleaseWaitSeconds` が上限）。待ち切れない・取得できない（release.yml が添付していない）と止まるので、Actions の「Create checksums」ステップを確認して `-SkipTag -SkipBuild` で再実行する。公開後は Release ページで、本文の 2 行と `SHA256SUMS.txt` の中身が一致し、ダウンロードした exe・ZIP の `Get-FileHash -Algorithm SHA256` とも一致することを確かめる。形式と計算は `tools/checksums.ps1` の 1 か所にある（ハッシュは .NET の SHA256 で計算し、Get-FileHash は使わない。5.1 では PSModulePath によって読み込めないため）。**公開の前に同じタグで release.yml を再実行すると**、`SHA256SUMS.txt` が ZIP の行だけで上書きされ本文も雛形に戻るので、`publish-release.ps1 -Version X.Y.Z -SkipTag -SkipBuild` をもう一度実行して揃える。公開した後は release.yml を再実行しない（添付ファイルの差し替えは GitHub に拒否されるが、本文は雛形に戻り得る）
- **公開の照合（Issue #2505）**: 添付ファイルは ZIP・インストーラー・`SHA256SUMS.txt` の 3 つちょうどで、GitHub に載っている中身のハッシュが一致しなければ公開しない。「変更できない状態（immutable）になっていません」と警告されたら、リポジトリの設定（immutable releases）が外れている
  - #2268 より前に作ったタグには `publish-release.ps1 -SkipTag -SkipBuild` を使えない（Release に `SHA256SUMS.txt` が添付されていないため、上限まで待って止まる）
- **本文の上限は 125,000 文字**: 超えると `release-notes.ps1` が分類行と各項目の見出し行（行頭の `- `）だけに絞り、タグ時点の CHANGELOG へのリンクを添える。見出しだけでも超えるときは収まる分だけ載せて「ほか N 件」と示す。組み立ては `release-notes.ps1` の 1 か所にあるので、雛形（動作環境など）を変えるときはそこを直す
- **GitHub Release の作成待ち**: `release.yml` は 3〜6 分かかる。`publish-release.ps1` は既定で最大 900 秒待つ（`-ReleaseWaitSeconds` で変更可）。待ち切れずに止まったら、Release の作成を確かめてから `-SkipTag -SkipBuild` で再開する
- **CHANGELOG.md の `### Unreleased`**: `bump-version.ps1` は既存 `### Unreleased` セクションを検出すると、見出しを `### vX.Y.Z (date)` にリネームする。Unreleased に本文があればそれを正典として採用し、コミットメッセージからの自動生成エントリは破棄する（本文が空のときだけ自動生成を採用）。Unreleased が存在しない場合は「# 更新履歴」直後に新規セクションを挿入する従来挙動。

## CHANGELOG.md `### Unreleased` 運用ルール

リリース後に追加する PR が CHANGELOG エントリを記載する場合、必ず **`# 更新履歴` 直下** に `### Unreleased` セクションを作成（または既存セクションに追記）すること。
最新リリース版セクション（`### vX.Y.Z`）の**下**に `### Unreleased` を置くと、構造が壊れる（次回 `bump-version.ps1` の自動検出にもヒットしない）。

```markdown
# 更新履歴

### Unreleased            ← 必ずここ（先頭）
**バグ修正**
- ...

### v2.8.1 (2026-05-11)   ← 既存リリース版はこの下
...
```
