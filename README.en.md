# KINFX Trade Copier

[繁體中文](README.zh-HK.md) · **English** · [日本語](README.ja.md) · [한국어](README.ko.md)

Copy orders for one instrument from a leader to several connected NinjaTrader 8 accounts. Give each follower its own size, contract cap and local risk limits. V2 supports all connected accounts, including Sim, Playback, Eval, Funded and Live. One standard build covers every account type.

**Dry Run** records decisions without sending provider orders. With Dry Run off, Start can place real orders and Flatten can act even when copying is stopped. Check the account names and contract month before confirming.

## Quick start

1. Start NinjaTrader once. From the repository root, run the [installer](scripts/install.ps1) in PowerShell with `powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1`. Press **F5** in the **NinjaScript Editor**.
2. Open **New → KINFX Trade Copier**. Connect the accounts you intend to use and press **Refresh**.
3. Select **Leader** and enter an exact **Instrument**. Use the picker to check the expiry. Verify any suggested front month in NinjaTrader.
4. Tick **On** for each follower. Open **Edit** and review the 1 / 2 / 5 sizing preview, maximum contracts and risk limits. Start with flat accounts and no working orders on this instrument.
5. Choose **Dry Run** or normal execution. Press **Start Copying** and review the scope. The session pill shows the engine state. Restarting the window never starts a session automatically.

## Monitor

A tick selects a follower. Highlight rows with Ctrl or Shift to edit, bulk apply or flatten that selection. **Tick All** applies to visible eligible rows. Search with Ctrl+F and clear with Esc. **Columns** reveals optional values including drift and cash balance.

**Pause Entries** blocks new entries. Working orders may fill and exits remain managed. **Resume** skips entries seen during the pause. **Stop** detaches once the instrument is flat and outstanding work has settled. **Flatten Followers** targets the managed session. Check the frozen list and instrument in the confirmation. The leader requires a separate opt-in.

The four cards show active versus selected followers, paused and locked counts, unprotected lots and follower P/L. The footer uses the same P/L. Mixed currencies have no combined monetary value.

## Settings

| Category | What to do |
| --- | --- |
| Accounts | Select one or more accounts. Edit a single account or check the fields to apply in bulk. Review the observed baseline, high-water mark and lock reason. |
| Copy Defaults | Choose Ratio or Fixed, rounding and Clamp or Skip. New accounts start at 1×, a cap of 10, Mirror TP/SL on and Auto Re-follow on. Applying defaults to existing followers is explicit. |
| Risk & Presets | Check the data date and proposed changes against current firm rules. Daily targets remain personal. The optional loss limit can change an existing limit. |
| Session & Trading Day | Choose confirmations, Windows time zone, boundary hour and pause or notify. The boundary preserves baselines and locks. Reset baselines explicitly while flat. |
| Alerts & Display | Configure sounds, optional email via NT Share services, cooldown, drift ticks and currency symbols. Find the settings folder here. |

Mirror TP/SL follows protective orders. Market exits still follow when it is off. The local trailing drawdown uses the observed high-water mark. Consistency depends on entered history and is advisory.

## Resolving problems

Open **Issues** for lock reasons and pending flatten requests. Compare positions, working orders and pending calls with the provider before choosing a reconciliation action. Abandoning a request cannot cancel an accepted order. Unlocking requires a separate check. Consult the [operating guide](docs/SAFETY-HOLD.md).

Filter **Logs** by account, level or text. Masked export writes the filtered events to the logs folder. Review exports before sharing. Daily files and clipboard text can contain identifiers.

## Build and support

The Windows target is NinjaTrader **8.1.9.3**, .NET Framework 4.8 and C# 7.3. See [installation and verification](docs/BUILD.md), [known limitations](docs/KNOWN-ISSUES.md), [verification inventory](docs/PROGRESS.json) and [contributing](CONTRIBUTING.md). Native Windows, WPF and provider acceptance remain pending for this source.

[MIT License](LICENSE) · Provided without warranty. You are responsible for use and trading risk. Connections, fills and provider behavior can delay or change orders. Local controls cannot guarantee execution prices, loss limits or compliance with firm rules.

[Buy Me a Coffee](https://buymeacoffee.com/kinfxhk) · [GitHub Sponsors](https://github.com/sponsors/Kinfxhk)
