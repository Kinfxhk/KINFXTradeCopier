# KINFX Trade Copier

[繁體中文](README.zh-HK.md) · **English** · [日本語](README.ja.md) · [한국어](README.ko.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-E7BC67.svg)](LICENSE)
[![NinjaTrader](https://img.shields.io/badge/NinjaTrader-8.1.9.3-42D6A0.svg)](docs/BUILD.md)
[![Portable Checks](https://github.com/Kinfxhk/KINFXTradeCopier/actions/workflows/portable.yml/badge.svg)](https://github.com/Kinfxhk/KINFXTradeCopier/actions/workflows/portable.yml)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-Support-FFDD00?logo=buy-me-a-coffee&logoColor=black)](https://buymeacoffee.com/kinfxhk)

Free, open-source (MIT) **multi-account trade copier for NinjaTrader 8 (V2)**. Pick one leader account to synchronize orders for an instrument across multiple follower accounts, with per-account sizing, contract caps, and local risk controls.

V2 ships as a **single standard build** that works out of the box with every connected NinjaTrader 8 account — **Sim, Playback, Prop Firm Eval, Funded, and Live** — with a built-in **Dry Run** toggle available anytime.

![KINFX Trade Copier V2 Monitor View (synthetic demo)](docs/screenshots/tour-monitor-en.png)

> **Execution Notice:** With **Dry Run** enabled, KINFX logs decisions without placing provider orders. With Dry Run off, **Start Copying** places live orders and **Flatten** actions execute directly (even when copying is stopped). Always confirm account names and contract month before confirming.

---

## Key Features

- **Unrestricted Standard Build**: Every connected NT8 account (Sim / Playback / Eval / Funded / Live) uses the exact same workflow — one `.cs` AddOn, zero special defines.
- **Flexible Per-Account Sizing**: Choose **Ratio** or **Fixed Quantity**, **Floor / Nearest / Ceiling** rounding, sensible default **Max Contracts (10)** with **Clamp** or **Skip**, and a live `1 / 2 / 5` leader-to-follower quantity preview.
- **TP/SL Mirroring & Continuous Copying**: **Mirror TP/SL orders** (with FIFO OCO group allocation) and **Auto Re-follow (ON by default)** across trade cycles, plus proportional scaling for Fixed-mode partial exits and scale-in protection.
- **Local Risk Guards & Presets**: Per-account Daily Target (Tgt), Daily Loss Limit (DLL), Flat on Limit, Equity Floor, Local Trailing Drawdown, and Consistency advisory — plus editable Prop Firm presets and checkbox-gated **Bulk Apply**.
- **Explicit Flatten & Reconciliation**: Frozen scopes for Single / Selected / Managed Followers (leader opt-in only), unified anti-duplicate `FlattenCoordinator`, dedicated **Issues & Reconciliation** drawer for locks and uncertain flattens, and XML v3 persistence with automatic `.v2.bak` migration.
- **Obsidian Dark UI in 4 Languages**: Streamlined **Monitor / Settings / Logs** tabs plus persistent Issues drawer in **English, 繁體中文, 日本語, and 한국어**, with sound alerts, collapsible NT8 Share Services email alerts, and masked log export.

---

## Quick Start (5 Steps)

1. Start NinjaTrader 8 once. From the repository root, run the [installer](scripts/install.ps1) in PowerShell (copies the standard source verbatim, backs up any prior file, and verifies SHA-256), then press **F5** in the **NinjaScript Editor**:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
   ```
2. Open **New → KINFX Trade Copier**, connect the accounts you want to use, and press **Refresh**.
3. Select **Leader** and enter the exact **Instrument** (use **Pick ▾** to select common futures and verify the front contract month in NinjaTrader).
4. Tick **On** for each follower; click **Edit** to inspect the live `1 / 2 / 5` sizing preview, contract cap, and risk limits. Ensure all selected accounts are flat with no working orders on this instrument.
5. Choose **Dry Run** or normal execution, press **Start Copying**, and review the scope confirmation dialog. Reopening the window never starts copying automatically.

> Preview or safely uninstall (settings are preserved): `.\scripts\install.ps1 -WhatIf` · `.\scripts\install.ps1 -Remove`

---

## Interface Tour

### Monitor

- **Top Status & Session Strip**: Single engine snapshot drives the status pill (`Stopped` / `Copying` / `Paused` / `Error`), Dry Run indicator, persistent **Issues** button, and language switcher.
- **Four KPI Cards**: Active / Selected followers, Paused / Locked count, Unprotected Lots, and Follower P/L (matching the footer; mixed currencies are never summed).
- **Controls & Flattening**: Tick **On** to follow; Ctrl/Shift-highlight rows to bulk-edit or flatten; **Pause Entries** stops new entries while continuing to manage exits; **Flatten Followers** targets only managed session followers (leader requires explicit opt-in). Press `Ctrl+F` to search, `Esc` to clear, and **Columns ▾** to toggle 14 extra columns including Drift, Balance, Tgt, and DLL.

### Settings

![KINFX Trade Copier V2 Settings View (synthetic demo)](docs/screenshots/tour-settings-en.png)

| Category | What You Can Configure |
| --- | --- |
| **Accounts** | Search and multi-select accounts; open the 4-tab Account Editor (with live 1/2/5 preview) or checkbox-gated Bulk Apply (preserves aliases, baselines, and latches); inspect observed baseline, high-water mark, and lock state. |
| **Copy Defaults** | Configure defaults for new accounts — Ratio or Fixed, rounding, Max Contracts (default 10), Clamp or Skip, Mirror TP/SL (on), and Auto Re-follow (on) — and explicitly apply to selected followers. |
| **Risk & Presets** | Browse editable Prop Firm reference presets with data date and field-by-field change preview; optionally apply soft DLL while keeping personal daily targets. |
| **Session & Trading Day** | Toggle Dry Run and per-action confirmations, configure Windows time zone, day boundary hour, and boundary action (Pause or Notify), plus explicit baseline reset while flat. |
| **Alerts & Display** | Toggle sound alerts, configure collapsible NinjaTrader Share Services email alerts and cooldown, set drift warning ticks and currency display, and view the settings folder path. |

> Market exits still follow when Mirror TP/SL is turned off. Local trailing drawdown uses the observed high-water mark; consistency depends on supplied history and is advisory only.

<details>
<summary>More Screenshots: Issues & Reconciliation Drawer / Logs Tab</summary>

#### Issues & Reconciliation
Lists every lock reason and pending flatten request. Verify actual positions, working orders, and pending provider work before choosing Confirm Flat, Abandon, or Unlock (see [Operating Safety Guide](docs/SAFETY-HOLD.md)).

![KINFX Trade Copier V2 Issues Drawer (synthetic demo)](docs/screenshots/tour-issues-en.png)

#### Logs
Filter by severity, account, or text; switch to plain text, copy rows, or export redacted logs with account names and emails masked.

![KINFX Trade Copier V2 Logs Tab (synthetic demo)](docs/screenshots/tour-logs-en.png)

</details>

> Tour screenshots are rendered from real WPF controls using synthetic demo data ([Tour.cs](docs/screenshots/Tour.cs)); no real accounts or broker orders are involved.

---

## Compatibility, Verification & Docs

- **Target Environment**: Windows · **NinjaTrader 8.1.9.3** · .NET Framework 4.8 · C# 7.3
- **Settings Folder**: `Documents\NinjaTrader 8\templates\KINFXTradeCopier\` (preserved across upgrades and uninstall)
- **Verification Status**: Verified on Windows with NT8 8.1.9.3 compilation, 429 C#/WPF offline tests, 471 Python/PowerShell tests, and a live single-Sim NT8 compile & UI smoke test. Multi-account live broker fill testing and firm-rule verification remain the operator's responsibility.
- **Documentation**: [Build & Verification](docs/BUILD.md) · [Operating Safety Guide](docs/SAFETY-HOLD.md) · [Known Limitations](docs/KNOWN-ISSUES.md) · [Verification Inventory](docs/PROGRESS.json) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md)

---

## Disclaimer & Support

Licensed under the [MIT License](LICENSE) and provided "as is", without warranty of any kind. You are solely responsible for trading decisions and risk. Connectivity, platform state, slippage, and provider ordering can delay or alter fills; local controls cannot guarantee execution prices, loss caps, or prop-firm rule compliance.

Maintainer links & prop-firm resources (includes affiliate/referral links unrelated to this open-source code): **<https://linktr.ee/kinfx>**

**[☕ Buy Me a Coffee](https://buymeacoffee.com/kinfxhk)** · **[GitHub Sponsors](https://github.com/sponsors/Kinfxhk)**
