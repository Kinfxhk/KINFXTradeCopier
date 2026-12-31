# Verification matrix

[Build commands](BUILD.md) · [Source and fixture inventory](PROGRESS.json) · [Historical evidence](EVIDENCE.json)

| Layer | Evidence to capture | Limit |
| --- | --- | --- |
| Portable CI | Python versions, language table, guard, installer parse and temporary-tree integration, Python specification cases | No NinjaTrader session |
| Pure | RiskTests manifest, compiler, XML migration, sizing and notification results | Framework helpers only |
| Engine | EngineTests and EngineSafetyTests, all cases with provider fakes | Simulated callbacks and dispatch |
| Independent | EngineIndependentReview cases, including unknown flatten acceptance | Independent synthetic fixtures |
| Windows compile | Installed 8.1.9.3 assembly versions, diagnostics, SHA-256 and NinjaScript Editor F5 | Build compatibility |
| WPF | STA host counts, exceptions, WhitePx and label checks, all four languages | Synthetic dashboard and dialogs |
| Native session | [Rehearsal](SIM-TEST-PLAN.md), provider logs, exact build, account count and recovery evidence | Only the exercised combinations |

## Desktop acceptance

Test English, written Traditional Chinese, Japanese and Korean. Use 960 × 640, 1160 × 760, 1280 × 800, 1440 × 900 and 1920 × 1080 DIP. Repeat on Windows at 100%, 125%, 150%, 175% and 200% scaling. Record effective DPI separately from bitmap output resolution.

Use 0, 1, 5, 10, 30 and 50 accounts. Include long broker names, mixed currencies, disconnected followers, locks, pending reconciliation and long provider messages. Verify scrolling, inactive selections, tab switching, Ctrl+F, Esc, Tab, Shift+Tab, Enter, paste, IME, focus indicators, keyboard navigation and screen reader labels. Check the column menu, picker and every dialog. Confirm invalid drafts cannot start a session, cancellation leaves settings unchanged and bulk changes preserve identity and history.

Match each run manifest to its exact source and fixtures. Missing, timed out or incomplete runs require investigation. Discovery counts alone do not demonstrate execution.
