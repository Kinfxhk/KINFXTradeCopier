# KINFX Trade Copier

**繁體中文** · [English](README.en.md) · [日本語](README.ja.md) · [한국어](README.ko.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-E7BC67.svg)](LICENSE)
[![NinjaTrader](https://img.shields.io/badge/NinjaTrader-8.1.9.3-42D6A0.svg)](docs/BUILD.md)
[![Portable Checks](https://github.com/Kinfxhk/KINFXTradeCopier/actions/workflows/portable.yml/badge.svg)](https://github.com/Kinfxhk/KINFXTradeCopier/actions/workflows/portable.yml)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-Support-FFDD00?logo=buy-me-a-coffee&logoColor=black)](https://buymeacoffee.com/kinfxhk)

免費、開源（MIT）的 **NinjaTrader 8 多帳戶跟單工具（V2）**。選擇一個主帳戶，即可將指定合約的訂單同步複製至多個跟單帳戶，並為每個帳戶獨立設定口數模式、持倉上限與本機風控。

V2 採用**單一標準版本**，開箱支援所有已連線的 NinjaTrader 8 帳戶——包括 **Sim、Playback、Prop Firm Eval、Funded 及 Live（實盤）**，並內建可隨時切換的 **模擬執行（Dry Run）** 模式。

![KINFX Trade Copier V2 監察介面（合成示範）](docs/screenshots/tour-monitor-zh.png)

> **交易模式提醒：** 開啟 **Dry Run（模擬執行）** 時只會記錄跟單決策，不會向任何供應商發送訂單；關閉後按「開始跟單」會向已選帳戶發送真實訂單，平倉操作亦會直接生效。確認前請務必核對帳戶名稱與合約月份。

---

## 核心特色

- **無帳戶類型封鎖**：所有已連線的 NT8 帳戶（Sim / Playback / Eval / Funded / Live）使用完全一致的介面與流程，單一 `.cs` 檔案安裝即用。
- **靈活口數與上限控制**：支援 **比例（Ratio）** 與 **固定口數（Fixed）**、**向下取整／四捨五入／向上取整（Floor / Nearest / Ceiling）**、預設上限 **10 口** 及 **縮減至上限（Clamp）／整筆略過（Skip）**，編輯時即時預覽主帳戶 1 / 2 / 5 口的實際跟單口數。
- **止盈／止損與自動重跟**：支援 **同步止盈／止損單（Mirror TP/SL，含 OCO 分配）** 與 **自動重新跟單（Auto Re-follow，預設開啟）**，並於 Fixed 模式下按持倉比例準確縮放分批平倉與保護單。
- **完整本機風控與範本**：每個帳戶獨立設定每日盈利目標（Tgt）、每日虧損上限（DLL）、達限自動平倉（Flat on Limit）、權益下限（Equity Floor）、本機追蹤回撤（Local Trail）與一致性提示，內建可編輯 Prop Firm 範本與勾選式 **批量套用（Bulk Apply）**。
- **保護與核對機制**：區分單一帳戶／所選帳戶／受管理跟單帳戶的平倉範圍（主帳戶須另行勾選）、統一防重複平倉協調器，以及獨立 **問題與核對** 側邊面板處理鎖定與待確認平倉；舊版 XML v2 設定升級時自動備份 `.v2.bak` 並無縫遷移至 XML v3。
- **Obsidian 深色四語言介面**：精簡為 **監察／設定／日誌** 三大分頁＋常駐問題抽屜，原生支援 **繁體中文、English、日本語、한국어**，內建提示音、可折疊 NT8 Share Services 電郵提醒與遮罩日誌匯出。

---

## 五步快速開始

1. 先啟動過一次 NinjaTrader 8，然後在專案根目錄以 PowerShell 執行 [安裝程式](scripts/install.ps1)（會直接複製標準源碼、自動備份舊檔並核對 SHA-256），再於 **NinjaScript Editor** 按 **F5** 編譯：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
   ```
2. 在 NinjaTrader 開啟 **New → KINFX Trade Copier**，連線至所需帳戶後按「重新整理」。
3. 選擇「主帳戶」及輸入完整「合約」名稱（可按「選擇 ▾」挑選常見期貨與近月合約，並在 NinjaTrader 核實主力月份）。
4. 勾選要跟單的帳戶；按「編輯」可查看主帳戶下單 1 / 2 / 5 口時的實際跟單口數、上限與風控設定。開始前請確認所選帳戶在該合約均為空倉且無掛單。
5. 依需要開啟 **模擬執行（Dry Run）** 或切換至正常交易，按「開始跟單」並核對範圍確認視窗即可開始。重啟視窗永遠不會自動開始跟單。

> 安裝腳本亦支援預覽與安全移除（不會刪除你的設定檔）：`.\scripts\install.ps1 -WhatIf` · `.\scripts\install.ps1 -Remove`

---

## 介面導覽

### 監察（Monitor）

- **頂部狀態與控制列**：由單一引擎快照驅動狀態標籤（已停止／跟單中／已暫停／錯誤）、Dry Run 指示、常駐「問題」按鈕及語言切換。
- **四張摘要卡**：即時顯示跟單中／已選取、已暫停／已鎖定、未受保護口數及跟單帳戶損益（與頁尾完全一致，不混算不同貨幣）。
- **操作與平倉**：勾選「開」代表加入跟單；按 Ctrl／Shift 反白多列可批量編輯或平倉；「暫停新單」會停止新進場同時持續管理既有出場單；「平倉跟單帳戶」僅作用於本次受管理跟單帳戶，如需包含主帳戶須額外勾選。按 `Ctrl+F` 搜尋、`Esc` 清除，並可透過「欄位 ▾」自訂顯示偏差、餘額、Tgt／DLL 等 14 項進階欄。

### 設定（Settings）

![KINFX Trade Copier V2 設定介面（合成示範）](docs/screenshots/tour-settings-zh.png)

| 分類 | 功能說明 |
| --- | --- |
| **帳戶設定** | 搜尋並選取單一或多個帳戶；開啟 4 分區帳戶編輯視窗（附 1/2/5 口即時預覽）或勾選式批量套用（不覆寫別名、基準或歷史鎖定）；檢視已記錄基準、權益峰值與鎖定狀態。 |
| **跟單預設** | 設定新帳戶的預設口數模式（Ratio／Fixed）、取整規則、最大口數（預設 10）、超限處理（Clamp／Skip）、同步止盈／止損單（預設開）及自動重新跟單（預設開），並可明確套用至所選帳戶。 |
| **風控與範本** | 瀏覽內建 Prop Firm 參考範本（顯示資料日期與逐欄變更預覽），選擇是否套用軟性 DLL，保留個人每日盈利目標。 |
| **交易日與確認** | 設定 Dry Run、各類操作確認開關、Windows 時區、交易日分界時間與分界動作（暫停新單／僅通知），並提供空倉時手動重設基準。 |
| **提醒與顯示** | 開關提示音、設定可折疊的 NinjaTrader Share Services 電郵提醒與冷卻時間、偏差警示跳數、貨幣符號顯示，並查看設定資料夾位置。 |

> 關閉「同步止盈／止損單」後仍會同步主帳戶的市價平倉指令。本機追蹤回撤依已記錄之權益峰值計算；一致性比例取決於輸入的歷史數據，僅供參考。

<details>
<summary>查看更多介面截圖：問題與核對面板 ／ 日誌分頁</summary>

#### 問題與核對面板（Issues & Reconciliation）
集中列出所有鎖定原因與待確認平倉請求，對照供應商實際持倉、有效掛單與待處理請求後，可進行核對確認、放棄平倉或安全解除鎖定（詳見 [操作安全指南](docs/SAFETY-HOLD.md)）。

![KINFX Trade Copier V2 問題與核對面板（合成示範）](docs/screenshots/tour-issues-zh.png)

#### 日誌（Logs）
支援按等級、帳戶與關鍵字篩選，可切換純文字視圖、複製選取行或匯出已遮蔽帳戶與電郵的日誌檔。

![KINFX Trade Copier V2 日誌分頁（合成示範）](docs/screenshots/tour-logs-zh.png)

</details>

> 以上導覽截圖由實機 WPF 控制項配合合成示範資料產生（[Tour.cs](docs/screenshots/Tour.cs)），不含真實帳戶或券商資料。

---

## 相容性、驗證與文件

- **目標環境**：Windows · **NinjaTrader 8.1.9.3** · .NET Framework 4.8 · C# 7.3
- **設定檔位置**：`Documents\NinjaTrader 8\templates\KINFXTradeCopier\`（移除外掛時保留）
- **測試現況**：已完成 Windows NT8 8.1.9.3 離線編譯、429 項 C#/WPF 測試、471 項 Python／PowerShell 測試與單一 Sim 帳戶實機編譯及 UI 煙霧測試；多帳戶實盤券商成交與規則合規仍須由使用者自行在模擬環境充分驗證。
- **延伸文件**：[安裝與離線驗證](docs/BUILD.md) · [操作安全指南](docs/SAFETY-HOLD.md) · [已知限制](docs/KNOWN-ISSUES.md) · [驗證清單](docs/PROGRESS.json) · [安全回報](SECURITY.md) · [參與貢獻](CONTRIBUTING.md)

---

## 免責聲明與支援

本軟件以 [MIT 授權](LICENSE) 按現狀提供，不附帶任何明示或暗示保證。作者及貢獻者對任何交易結果或資金損失概不負責；網路連線、平台狀態、滑點與供應商回報順序均可能導致訂單延遲或差異，本機風控亦不保證成交價、最大虧損或符合特定公司規則。

維護者連結與 Prop Firm 資訊（含部分聯盟／推薦連結，不影響本開源軟件）：**<https://linktr.ee/kinfx>**

**[☕ Buy Me a Coffee](https://buymeacoffee.com/kinfxhk)** · **[GitHub Sponsors](https://github.com/sponsors/Kinfxhk)**
