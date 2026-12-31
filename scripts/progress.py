"""Reproducible verification inventory. Discovery and execution are separate facts."""
import argparse
import json
from pathlib import Path
import sys

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent))
import offline

ROOT = offline.ROOT
DEST = ROOT / 'docs/PROGRESS.json'


def matrix():
    files = {'tests/' + f: (ROOT / 'tests' / f).read_bytes() for f in sum(offline.FIXTURES.values(), [])}
    manifest = offline.fixture_manifest(files)
    source = (ROOT / offline.SOURCE).read_bytes()
    checks = {}
    for mode, fixtures in offline.FIXTURES.items():
        checks[mode] = {
            'cases_discovered': sum(len(manifest[f]['names']) for f in fixtures),
            'fixtures_sha256': {f: manifest[f]['sha256'] for f in fixtures},
            'windows_result': 'pending',
        }
    checks['compile'] = {'target': 'NinjaTrader 8.1.9.3 / .NET Framework 4.8 / C# 7.3', 'windows_result': 'pending'}
    checks['ui']['languages'] = ['en', 'zh', 'ja', 'ko']
    checks['ui']['widths_dip'] = [960, 1160, 1280, 1440, 1920]
    checks['ui']['runner_sha256'] = offline.digest((ROOT / 'tests/UiTestRunner.cs').read_bytes())
    checks['portable'] = {'workflow': '.github/workflows/portable.yml', 'result': 'see matching CI run'}
    checks['nt8_session'] = {'procedure': 'docs/SIM-TEST-PLAN.md', 'windows_result': 'pending'}
    return {'schema': 2, 'source_sha256': offline.digest(source),
            'checks': checks, 'results': 'Match source and fixture hashes to .artifacts/<run>/result.json',
            'historical_only': ['docs/EVIDENCE.json', 'docs/BASELINE-2026-10-14.json']}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args(argv)
    data = matrix()
    rendered = (json.dumps(data, indent=2, ensure_ascii=False) + '\n').encode()
    if args.check:
        if not DEST.exists() or DEST.read_bytes() != rendered:
            print('PROGRESS_STALE run python -B scripts/progress.py')
            return 1
    else:
        DEST.write_bytes(rendered)
    print('PROGRESS_OK', data['source_sha256'], len(data['checks']), 'verification categories')
    return 0


if __name__ == '__main__':
    sys.exit(main())
