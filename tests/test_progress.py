"""A case count cannot be presented as a successful test run."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'scripts'))
import progress


class VerificationMatrix(unittest.TestCase):
    def test_fresh_source_and_fixture_hashes(self):
        data = json.loads(progress.DEST.read_text(encoding='utf-8'))
        self.assertEqual(data, progress.matrix())
        self.assertEqual(data['source_sha256'], hashlib.sha256((ROOT / progress.offline.SOURCE).read_bytes()).hexdigest())
        for mode in ('pure', 'engine', 'independent', 'ui'):
            item = data['checks'][mode]
            self.assertGreater(item['cases_discovered'], 0)
            for name, digest in item['fixtures_sha256'].items():
                self.assertEqual(digest, hashlib.sha256((ROOT / 'tests' / name).read_bytes()).hexdigest())

    def test_windows_results_are_separate_from_discovery(self):
        data = progress.matrix()
        for name in ('compile', 'pure', 'engine', 'independent', 'ui', 'nt8_session'):
            self.assertEqual('pending', data['checks'][name]['windows_result'])
        self.assertNotIn('score', data)
        self.assertEqual(2, len(data['historical_only']))
        for name in data['historical_only']:
            self.assertTrue((ROOT / name).is_file())
        self.assertEqual(['en', 'zh', 'ja', 'ko'], data['checks']['ui']['languages'])

    def test_check_is_read_only(self):
        before = progress.DEST.read_bytes()
        result = subprocess.run([sys.executable, '-B', str(ROOT / 'scripts/progress.py'), '--check'],
                                capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(before, progress.DEST.read_bytes())
        self.assertIn('PROGRESS_OK', result.stdout)
