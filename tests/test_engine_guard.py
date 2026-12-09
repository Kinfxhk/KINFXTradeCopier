"""CLI regression tests for scripts/engine_guard.py."""
from pathlib import Path
import re
import subprocess
import sys
import unittest

sys.dont_write_bytecode = True

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / 'scripts' / 'engine_guard.py'


def run_guard(*args):
    return subprocess.run(
        [sys.executable, '-B', str(SCRIPT), *args],
        cwd=ROOT,
        capture_output=True,
        text=True,
    )


class EngineGuardCliTests(unittest.TestCase):
    def test_no_args_prints_sha256(self):
        res = run_guard()
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        self.assertEqual(res.stderr, '')
        self.assertRegex(res.stdout.strip(), r'^[0-9a-f]{64}$')

    def test_check_without_hash_prints_usage_and_exits_2_without_traceback(self):
        res = run_guard('--check')
        self.assertEqual(res.returncode, 2, res.stdout + res.stderr)
        self.assertEqual(res.stdout.strip(), 'usage: python scripts/engine_guard.py --check HEX')
        self.assertEqual(res.stderr, '')
        self.assertNotIn('Traceback', res.stdout + res.stderr)

    def test_check_with_empty_hash_is_a_mismatch_not_a_missing_argument(self):
        res = run_guard('--check', '')
        self.assertEqual(res.returncode, 1, res.stdout + res.stderr)
        self.assertTrue(res.stdout.startswith('ENGINE_CHANGED '), res.stdout)
        self.assertEqual(res.stderr, '')

    def test_check_matching_hash_exits_0_with_engine_ok(self):
        printed = run_guard().stdout.strip()
        res = run_guard('--check', printed)
        self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
        self.assertEqual(res.stdout.strip(), 'ENGINE_OK')
        self.assertEqual(res.stderr, '')

    def test_check_mismatched_hash_exits_1_with_engine_changed(self):
        printed = run_guard().stdout.strip()
        res = run_guard('--check', '0' * 64)
        self.assertEqual(res.returncode, 1, res.stdout + res.stderr)
        self.assertEqual(res.stdout.strip(), 'ENGINE_CHANGED ' + printed)
        self.assertEqual(res.stderr, '')


if __name__ == '__main__':
    unittest.main(verbosity=2)
