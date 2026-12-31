# Developer guide

[繁體中文](DEVELOPERS.zh-HK.md) · [Build](BUILD.md) · [Testing](TEST-MATRIX.md)

The AddOn is one [C# source file](../src/AddOns/KINFXTradeCopier.cs) for the NinjaScript Editor. Keep C# 7.3, .NET Framework 4.8 and code-only WPF. Avoid platform-specific dependencies in the extracted pure region.

## Boundaries

- The pure region contains sizing, risk, XML persistence, preferences, event masking and the generated language table. Edit [strings.json](../i18n/strings.json), then run `python -B scripts/gen_lang.py`. Retain placeholders and written Traditional Chinese.
- Stage 2 freezes the span from the end of the pure region to AccountRow. Its normalized SHA-256 is `a92d583b3a51d951e15ad49856c5db4b42d019a4a8736a2d70aa5b0b942e71c4`. The guard must pass after regeneration.
- AccountRow maps telemetry onto UI properties. DashboardView renders a SessionSnapshot and keeps separate Monitor and Settings views. Inputs are created by ControlFactory with local CopierTheme resources. Dialogs own their drafts.
- KINFXTradeCopierTab coordinates persistence and account access. Only an explicit Start after successful commit can attach. Mode and flatten scope are captured before dispatch. The engine rechecks evidence for reconciliation.
- SettingsStore v3 separates copy, risk and observed state. BulkEdit.Patch accepts named fields only. Do not clone a whole account into another account. Session arming is never restored.
- NotifyPrefs reads legacy minute cooldowns and writes seconds. Sound and email are optional. Keep private data out of log failures. Export filters first, then masks.

## Running tests

Each zero-argument static void method in a fixture is a case. Keep helpers parameterized or give them a return value. The offline runner compares exact case names and source hashes, and checks for timeouts before accepting results. Framework-only tests use a separate process per case. WPF uses a repository-built STA host and synthetic rows.

Run `python -B scripts/progress.py` after changing source or test fixtures. Review the diff, run [the build commands](BUILD.md), and record platform-specific results separately. Keep historical evidence files unchanged.
