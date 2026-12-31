"""Filesystem failure logs must not echo exception text.

`IOException` / `UnauthorizedAccessException` messages embed the full path, and every message logged
from the settings and export paths is written to the daily log file. `LogExport.Reason` reduces the
failure to a stable, translatable class; these portable checks keep that property from regressing.
Stdlib only, no platform DLLs.
"""
import json
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / 'src' / 'AddOns' / 'KINFXTradeCopier.cs'
STRINGS = ROOT / 'i18n' / 'strings.json'

BANNED_LINES = (
    '"Log file write failed (daily log disabled for this session): "+ex.Message',
    'Log("Log export failed: "+ex.Message)',
    'Log("Settings NOT saved: "+ex.Message)',
    'Log("Settings index unreadable — Start blocked. "+ex.Message)',
    '"DURABLE LATCH WRITE FAILED: "+account+" / "+ex.Message',
    '"PERSISTENCE ERROR — entries paused, restart blocked until reviewed: "+ex.Message',
    '"Restore failed — Start blocked: "+ex.Message',
    'PositionConsistency.NotSaved,ex.Message',
    # Second re-audit: the unlock/latch and UI-action paths could carry the same file path, and the
    # generic catch classified the latch failure as Error, which also sent an email.
    'Log("Refresh error: "+ex.Message)',
    'Log("UI action failed: "+ex.Message)',
    'Log("Unlock refused: "+row.Name+": "+ex.Message)',
    'Log("Unlock refused: "+ex.Message)',
    'Log("Account sync error: "+ex.Message)',
    'Log("Auto re-follow error: "+ex.Message)',
    'Log(r.Name+": "+ex.Message)',
)


class FilesystemLogPrivacy(unittest.TestCase):
    def setUp(self):
        self.text = SOURCE.read_text(encoding='utf-8-sig')

    def test_filesystem_failures_log_a_reason_not_the_exception_text(self):
        for line in BANNED_LINES:
            self.assertNotIn(line, self.text)
        self.assertGreaterEqual(self.text.count('LogExport.Reason(ex)'), 10,
                                'every filesystem log site must go through LogExport.Reason')
        self.assertIn('public static string Reason(Exception ex)', self.text)
        self.assertIn('if (ex is UnauthorizedAccessException) return "access denied";', self.text)
        self.assertIn('if (ex is IOException) return "I/O error";', self.text)
        self.assertGreaterEqual(self.text.count('LogExport.Detail(ex)'), 7,
                                'I/O-safe detail must cover the UI-action and unlock logs')
        # The latch file must block Start in place instead of reaching Command's Error catch (email + path).
        self.assertIn('latchesUnreadable=true;Log("PERSISTENCE ERROR — risk latches unreadable, Start blocked: "+LogExport.Reason(ex));', self.text)
        self.assertIn('latchesUnreadable=false;MergeLatches();if(latchesUnreadable)return;', self.text)

    def test_helper_sits_in_the_pure_region_not_the_engine_span(self):
        pure_end = self.text.index('// END KINFX PURE')
        engine_end = self.text.index('    public sealed class AccountRow')
        self.assertLess(self.text.index('public static class LogExport'), pure_end)
        self.assertNotIn('LogExport.Reason', self.text[pure_end:engine_end])

    def test_export_filters_before_masking_and_accounts_for_removed_rows(self):
        code = self.text.split('void ExportLogFile()', 1)[1].split('string NotifyPath', 1)[0]
        self.assertIn('dashboard.FilteredLog', code)
        self.assertIn('Concat(saved.Keys)', code)
        self.assertIn('LogExport.Mask(l.Text,names)', code)
        self.assertNotIn('Append(l.Text)', code)

    def test_reason_words_are_translated(self):
        rows = json.loads(STRINGS.read_text(encoding='utf-8'))
        by_english = {row['en']: row for row in rows}
        for word in ('access denied', 'I/O error'):
            self.assertIn(word, by_english)
            for lang in ('zh', 'ja', 'ko'):
                self.assertTrue(by_english[word][lang].strip(), word + ' / ' + lang)


if __name__ == '__main__':
    unittest.main(verbosity=2)
