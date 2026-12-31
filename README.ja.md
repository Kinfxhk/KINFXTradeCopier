# KINFX Trade Copier

[繁體中文](README.zh-HK.md) · [English](README.en.md) · **日本語** · [한국어](README.ko.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-E7BC67.svg)](LICENSE)
[![NinjaTrader](https://img.shields.io/badge/NinjaTrader-8.1.9.3-42D6A0.svg)](docs/BUILD.md)
[![Portable Checks](https://github.com/Kinfxhk/KINFXTradeCopier/actions/workflows/portable.yml/badge.svg)](https://github.com/Kinfxhk/KINFXTradeCopier/actions/workflows/portable.yml)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-Support-FFDD00?logo=buy-me-a-coffee&logoColor=black)](https://buymeacoffee.com/kinfxhk)

無料・オープンソース（MIT）の **NinjaTrader 8 向け複数口座トレードコピアー（V2）** です。リーダー口座の指定銘柄の注文を複数のフォロワー口座へ同期し、口座ごとに枚数ルール、保有上限、ローカルのリスク管理を設定できます。

V2 は**単一の標準版**として提供され、**Sim、Playback、Prop Firm Eval、Funded、Live** を含むすべての接続済み NinjaTrader 8 口座にそのまま対応します。**ドライラン（Dry Run）** も標準搭載されています。

![KINFX Trade Copier V2 モニター画面（合成デモ）](docs/screenshots/tour-monitor-ja.png)

> **発注モードの注意：** **Dry Run（ドライラン）** がオンの間は判断のみを記録し、接続先へ発注しません。オフにすると「コピー開始」で実際に発注され、停止中でも決済操作は実行されます。確定前に口座名と限月を必ず確認してください。

---

## 主な機能

- **口座種別の制限なし**：Sim / Playback / Eval / Funded / Live の全接続口座を同一ワークフローで操作可能。単一 `.cs` ファイルでそのまま導入できます。
- **柔軟な枚数・上限設定**：**比率（Ratio）** と **固定枚数（Fixed）**、端数処理（**Floor / Nearest / Ceiling**）、初期上限 **10 枚** と **上限までに制限（Clamp）／スキップ（Skip）** に対応し、編集時にリーダー 1 / 2 / 5 枚のコピー枚数を即座にプレビューします。
- **利確・損切り同期と自動再フォロー**：**利確・損切り注文を同期（Mirror TP/SL・OCO 配分対応）** と **自動再フォロー（初期値オン）** を備え、Fixed モードの部分決済や買い増し後の保護枚数も建玉比率で正確に調整します。
- **ローカルリスク管理とプリセット**：口座ごとの日次利益目標、日次損失上限（DLL）、上限到達時決済、純資産下限、ローカル・トレーリングドローダウン、一貫性ガイドに加え、編集可能なプリセットと項目選択式の **一括適用（Bulk Apply）** を提供します。
- **安全な決済範囲と照合パネル**：単一口座／選択口座／管理中フォロワーの決済範囲を明確化（リーダーは別途チェックが必要）、重複決済防止、ロックおよび未確定決済を扱う **問題と照合** ドロワーを搭載。旧 XML v2 は `.v2.bak` を自動保存して XML v3 へ移行します。
- **4 言語対応 Obsidian ダーク UI**：**モニター／設定／ログ** の 3 タブ＋常駐問題パネルに整理。**日本語・English・繁體中文・한국어**、通知音、折りたたみ式メール通知（NT8 Share Services）、マスク付きログ出力に対応します。

---

## 5 ステップで始める

1. NinjaTrader 8 を一度起動した後、リポジトリのルートで PowerShell から [インストーラー](scripts/install.ps1) を実行し（標準ソースをそのまま配置・自動バックアップ・SHA-256 検証）、**NinjaScript Editor** で **F5** を押します：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
   ```
2. **New → KINFX Trade Copier** を開き、使用する口座に接続して「更新」を押します。
3. 「リーダー」と「銘柄」を選択します（「選択 ▾」から主要先物を選び、限月を NinjaTrader 側でも確認してください）。
4. フォロワーをチェックし、「編集」でリーダー 1 / 2 / 5 枚時のコピー枚数・上限・リスクを確認します。開始時は対象口座がすべてフラットかつ未約定注文なしの状態にしてください。
5. **Dry Run** または通常発注を選び、「コピー開始」を押して確認画面で対象を確かめます。ウィンドウを開き直しても自動で開始することはありません。

> 事前確認と安全なアンインストール（設定は保持）：`.\scripts\install.ps1 -WhatIf` · `.\scripts\install.ps1 -Remove`

---

## 画面ガイド

### モニター

- **上部セッションバー**：単一エンジンスナップショットで状態バッジ（停止中／コピー中／一時停止／エラー）、Dry Run 表示、常駐「問題」ボタン、言語切替を表示します。
- **4 枚のサマリーカード**：稼働中／選択済み、一時停止／ロック、未保護枚数、フォロワー損益（フッターと一致、異通貨は合算しません）。
- **操作と決済**：チェックでフォロー対象を指定し、Ctrl／Shift 選択で一括編集や決済が可能。「新規注文を一時停止」中も既存決済の管理を継続し、「フォロワーを一括決済」は管理中口座のみを対象とします（リーダーは明示チェック時のみ）。`Ctrl+F` 検索、`Esc` 解除、「列の表示 ▾」で 14 項目の追加列を切り替えられます。

### 設定

![KINFX Trade Copier V2 設定画面（合成デモ）](docs/screenshots/tour-settings-ja.png)

| カテゴリ | 設定内容 |
| --- | --- |
| **口座設定** | 口座の検索・複数選択、4 タブの個別編集（1/2/5 枚プレビュー付き）と項目選択式の一括適用（別名・基準値・ロック履歴は保持）、損益基準値や最高純資産額の確認。 |
| **コピーの初期設定** | 新規口座の Ratio／Fixed、端数処理、最大枚数（初期値 10）、Clamp／Skip、利確・損切り同期（オン）、自動再フォロー（オン）を設定し、選択フォロワーへ明示適用。 |
| **リスクとプリセット** | データ基準日と変更差分を確認しながらプリセットを適用。日次利益目標は個人設定を保持し、任意 DLL の適用可否を選択可能。 |
| **セッションと取引日** | Dry Run、操作前確認、Windows タイムゾーン、日付切替時刻、切替時の動作（一時停止／通知）、フラット時の手動基準値リセット。 |
| **通知と表示** | 通知音、折りたたみ式メール通知（NT8 Share Services）とクールダウン、乖離警告ティック、通貨記号、設定フォルダーの確認。 |

> 利確・損切り注文の同期をオフにしても成行決済はコピーされます。ローカルのトレーリングは記録した最高純資産額に基づき、一貫性は入力履歴に基づく参考値です。

<details>
<summary>その他の画面：問題と照合ドロワー ／ ログタブ</summary>

#### 問題と照合
ロック理由と保留中決済を一覧表示し、接続先の建玉・未約定注文を確認した上で照合確定・放棄・ロック解除を行えます（詳細は [運用ガイド](docs/SAFETY-HOLD.md)）。

![KINFX Trade Copier V2 問題と照合（合成デモ）](docs/screenshots/tour-issues-ja.png)

#### ログ
レベル・口座・文字列で絞り込み、プレーンテキスト切替、選択コピー、口座名やメールをマスクしたエクスポートに対応します。

![KINFX Trade Copier V2 ログ画面（合成デモ）](docs/screenshots/tour-logs-ja.png)

</details>

> 画面画像は実 WPF コントロールと合成デモデータで生成しています（[Tour.cs](docs/screenshots/Tour.cs)）。実口座や約定記録ではありません。

---

## 動作環境・検証状況・ドキュメント

- **対象環境**：Windows · **NinjaTrader 8.1.9.3** · .NET Framework 4.8 · C# 7.3
- **設定フォルダー**：`Documents\NinjaTrader 8\templates\KINFXTradeCopier\`（アンインストール時も保持）
- **検証状況**：Windows 上の NT8 8.1.9.3 コンパイル、C#/WPF テスト 429 件、Python／PowerShell テスト 471 件、および Sim 環境での実機コンパイル・UI 動作確認を通過済みです。複数実口座での約定検証および各社規則への適合確認は利用者側で行ってください。
- **関連ドキュメント**：[ビルドと検証](docs/BUILD.md) · [運用ガイド](docs/SAFETY-HOLD.md) · [既知の制約](docs/KNOWN-ISSUES.md) · [検証項目](docs/PROGRESS.json) · [セキュリティ](SECURITY.md) · [貢献方法](CONTRIBUTING.md)

---

## 免責事項とサポート

[MIT ライセンス](LICENSE)の下で無保証・現状のまま提供されます。利用および取引に伴うすべてのリスクは利用者が負うものとし、通信・約定・接続先動作による遅延や差異、各社ルール適合について保証しません。

メンテナーのリンク集（一部アフィリエイト／紹介リンクを含みますが本オープンソースとは独立しています）：**<https://linktr.ee/kinfx>**

**[☕ Buy Me a Coffee](https://buymeacoffee.com/kinfxhk)** · **[GitHub Sponsors](https://github.com/sponsors/Kinfxhk)**
