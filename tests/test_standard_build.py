"""Portable build contracts. Execution behavior is exercised by the audited C# fixtures."""
import importlib.util
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('offline', ROOT / 'scripts/offline.py')
offline = importlib.util.module_from_spec(spec)
spec.loader.exec_module(offline)


class StandardBuild(unittest.TestCase):
    def test_one_build_and_explicit_arming(self):
        text = (ROOT / offline.SOURCE).read_text(encoding='utf-8-sig')
        for retired in ('KINFX_SIM_TEST', 'KINFX_OFFLINE_FAKE', 'sim-allow.txt', 'DashboardSafety',
                        'ShowLive', 'SimScope(', 'typeof(Account).Assembly'):
            self.assertNotIn(retired, text)
        self.assertNotRegex(text, r'(?m)^\s*#\s*(?:define|undef|if)\b')
        engine = offline.extract(text, 'engine')
        self.assertNotIn('.Provider==Provider.', engine)
        self.assertIn('return a!=null&&Connected(a);', engine)
        self.assertEqual(1, text.count('engine.Start('))
        start = text[text.index('        void Start()\n'):text.index('        void Follow(AccountRow')]
        self.assertLess(start.index('TryCommitAndPersist(out error)'), start.index('engine.Start('))
        self.assertIn('if(demo)return;', text[text.index('void Send(string c)'):][:160])
        self.assertIn('engine.FlattenManagedFollowers(mode,include)', text)
        self.assertIn('engine.FlattenSelected(targets,inst,mode,include)', text)
        self.assertNotIn('dashboard.Rows.ToArray()', text)
        self.assertIn('engine.AcknowledgeFlattenConfirmed(item.AccountKey)', text)
        self.assertIn('engine.AcknowledgeFlattenAbandoned(item.AccountKey)', text)
        self.assertNotIn('MessageBox.Show', text)
        self.assertIn('System.Media.SystemSounds.Exclamation.Play()', text)
        self.assertIn('ExecutionMode mode', engine)

    def test_compiler_and_runtime_stay_isolated(self):
        host = (ROOT / 'tests/CompilerHost.cs').read_text()
        self.assertIn('LanguageVersion.CSharp7_3', host)
        self.assertIn('DefineDirectiveTriviaSyntax', host)
        self.assertIn('UndefDirectiveTriviaSyntax', host)
        self.assertNotIn('preprocessorSymbols:', host)
        self.assertIn('allowUnsafe:false', host)
        self.assertNotIn('NinjaTrader.Core', offline.FRAMEWORK)
        self.assertEqual(('.cs',), tuple({Path(n).suffix for n in sum(offline.FIXTURES.values(), [])}))

    def test_manifest_must_be_complete_and_unique(self):
        files = {'tests/' + name: (ROOT / 'tests' / name).read_bytes()
                 for name in sum(offline.FIXTURES.values(), [])}
        manifest = offline.fixture_manifest(files)
        self.assertIn('TenConsecutiveTradeCycles', manifest['EngineSafetyTests.cs']['names'])
        for bad in (b'', b'static void Dup() {} static void Dup() {}'):
            files['tests/RiskTests.cs'] = bad
            with self.assertRaises(offline.ManifestError):
                offline.fixture_manifest(files)
        path = ROOT / offline.SOURCE
        report = {'source_sha256': offline.digest(path.read_bytes()), 'mode': 'pure',
                  'manifest': {'RiskTests.cs': manifest['RiskTests.cs']}, 'cases': []}
        with self.assertRaises(offline.ManifestError):
            offline.check_snapshot(report, path)
        report['cases'] = [{'fixture': 'RiskTests.cs', 'case': n} for n in manifest['RiskTests.cs']['names']]
        offline.check_snapshot(report, path)
        report['source_sha256'] = 'changed'
        with self.assertRaises(offline.ManifestError):
            offline.check_snapshot(report, path)
        self.assertEqual('MISMATCH', offline.runtime_status(3))


if __name__ == '__main__':
    unittest.main()
