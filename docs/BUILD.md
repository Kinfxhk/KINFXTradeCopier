# Build and verification

The installable unit is [KINFXTradeCopier.cs](../src/AddOns/KINFXTradeCopier.cs). V2 targets NinjaTrader 8.1.9.3 on 64-bit Windows with .NET Framework 4.8, C# 7.3 and code-only WPF. Use Python 3.10 or later. Run commands at the repository root.

## Install or remove

Start NinjaTrader once so the Documents tree exists. Use Windows PowerShell.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1 -WhatIf
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

The installer scans all C# files under `bin\Custom` for another KINFX namespace. Move duplicates outside Custom before compiling. It stages the exact bytes beside the destination, compares SHA-256, atomically replaces the file and verifies the result. Existing versions go into `KINFX-backups\KINFXTradeCopier.yyyyMMdd-HHmmss-<id>.cs.bak` under the NinjaTrader documents folder. A failed post-install check restores the previous file.

Use `-NinjaDocs "D:\NinjaTrader 8"` to select a different documents tree. To install manually, place just the source file in `bin\Custom\AddOns`. In **New → NinjaScript Editor** press **F5** and check the diagnostics. Open **New → KINFX Trade Copier**. The copier starts stopped.

To remove it after resolving positions and closing the window, run the following command and press F5 again. Templates, settings, latches, backups and logs remain on disk.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1 -Remove
```

## Portable checks

```sh
python -B scripts/engine_guard.py --check 7655d4b0a0447f3efbb11c8d3faf845d1f95a87e8f440e6cbfaf4bd16a737b96
python -B scripts/gen_lang.py --check
python -B scripts/offline.py verify
python -B scripts/progress.py --check
python -B -m unittest discover -s tests -p 'test_*.py' -v
```

Use `python3` on macOS or Linux. These commands check the frozen span, translations, source and fixture inventory, packaging and Python specification. CI also parses and exercises the installer on a temporary Windows tree.

## Windows build, tests and screenshots

Run with an interactive desktop for WPF. The bin path below is the installation directory containing the NinjaTrader and Roslyn DLLs. Check the actual version before recording results.

```powershell
$nt = Join-Path $env:ProgramFiles 'NinjaTrader 8\bin'
(Get-Item (Join-Path $nt 'NinjaTrader.Core.dll')).VersionInfo.ProductVersion
python -B scripts/offline.py compile --nt-bin "$nt"
python -B scripts/offline.py pure --nt-bin "$nt"
python -B scripts/offline.py engine --nt-bin "$nt"
python -B scripts/offline.py independent --nt-bin "$nt"
python -B scripts/offline.py ui --nt-bin "$nt"
python -B scripts/offline.py tour --nt-bin "$nt" --output .\docs\screenshots
```

Check each exit code. Each run writes a separate `.artifacts/<mode>-<id>/result.json`. Match the production and fixture hashes to [PROGRESS.json](PROGRESS.json). Keep raw diagnostics private. Exit 1 indicates a failing case, 2 a harness or environment problem and 3 a missing case or changed input.

The compile mode reads installed platform references. Pure, engine and independent cases each run in a fresh process with Framework-only references and a runtime audit. UI mode builds the STA [host](../tests/UiTestRunner.cs) from source and loads the synthetic WPF suite with real platform references. It does not open an NT account. Git Bash users can also run `bash scripts/runui.sh --nt-bin "$nt"`.

Tour renders synthetic Monitor, Settings, Logs and Issues pages in en, zh, ja and ko at 1440 × 900 DIP and 144 DPI. The output names follow `tour-monitor-zh.png`. The checked-in PNGs are historical until regenerated on Windows. Verify clipping, popups and keyboard operation at native DPI separately using the [test matrix](TEST-MATRIX.md).
