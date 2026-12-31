# Security and trading safety

## V2 execution modes

KINFX Trade Copier has one unrestricted build for all connected NinjaTrader 8 accounts, including Sim, Playback, Eval, Funded and Live. Check the selected accounts, contract month and execution mode before confirming any action.

**Dry Run** logs the decisions the copier would make. It sends no order or flatten commands and provides no protection for existing positions. Dry Run does not change how the leader executes its own orders.

**With Dry Run off**, copying can submit, amend and cancel real orders. Flatten can act even when copying is stopped. Pausing entries leaves working orders and exit management active.

This software is experimental and provided without warranty under the [MIT License](LICENSE). You assume the risk of losses. Local controls cannot guarantee fills, protection, loss limits or compliance with account rules.

## Report a safety vulnerability

Treat unintended activation, orders sent during Dry Run, incorrect account selection, duplicate closes and missing or incorrectly sized protection as **P0**. If exposure is at risk, check actual positions and working orders immediately using native platform or broker controls. Contact the broker if the state is unclear.

[Open a private GitHub security advisory](https://github.com/Kinfxhk/KINFXTradeCopier/security/advisories/new). Include the commit or build, NinjaTrader version, execution mode, expected and observed behavior, and a minimal sequence using synthetic account names. Keep sensitive reports out of public issues.

Review even masked exports before sharing. Redact account and order identifiers, personal details, local paths, connection details and balances from logs, screenshots and clipboard text. Never include credentials, tokens or raw brokerage logs.

## CI boundary

Portable pull request checks have read-only repository access, no trading connection and no repository secrets. CodeQL can upload security findings. CI does not upload proprietary NinjaTrader binaries. Passing checks do not establish native platform compatibility or live execution safety.
