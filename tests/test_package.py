"""Public packaging hygiene, not proof of complete secret detection or trading safety."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
SKIP = {'.git', '.artifacts', '__pycache__'}
FORBIDDEN = {'.dll', '.exe', '.pdb', '.zip', '.pem', '.key'}
PATTERNS = {
    'private-key': re.compile('-----BEGIN ' + '(?:RSA |OPENSSH |EC )?PRIVATE KEY-----'),
    'github-token': re.compile('(?:gh' + 'p_|github_' + 'pat_)[A-Za-z0-9_]{20,}'),
    'personal-home-path': re.compile(r'C:[/\\]Users[/\\]', re.IGNORECASE),
}

MARKDOWN_LINK = re.compile(r'!?\[[^\]]*\]\(([^)]+)\)')


def find_broken_local_markdown_links(doc_path, text=None, root=ROOT):
    """Return (target, reason) pairs for local relative markdown links that escape root or do not exist."""
    raw_text = doc_path.read_text(encoding='utf-8') if text is None else text
    stripped = re.sub(r'```[\s\S]*?```', '', raw_text)
    stripped = re.sub(r'`[^`]*`', '', stripped)
    root_resolved = root.resolve()
    broken = []
    for match in MARKDOWN_LINK.finditer(stripped):
        dest = match.group(1).strip()
        if dest.startswith('<') and dest.endswith('>'):
            dest = dest[1:-1].strip()
        target = dest.split()[0] if dest else ''
        if not target or target.startswith(('http://', 'https://', 'mailto:', '#')):
            continue
        path_part = target.split('#', 1)[0]
        if not path_part:
            continue
        resolved = (doc_path.parent / path_part).resolve()
        try:
            resolved.relative_to(root_resolved)
        except ValueError:
            broken.append((target, 'escapes-repo-root'))
            continue
        if not resolved.is_file():
            broken.append((target, 'missing-file'))
    return broken

def public_files():
    for path in ROOT.rglob('*'):
        rel = path.relative_to(ROOT)
        if path.is_file() and not any(part in SKIP for part in rel.parts):
            yield path, rel

class PublicPackage(unittest.TestCase):
    def test_no_vendor_binaries_keys_or_environment_files(self):
        bad = [str(rel) for path, rel in public_files()
               if path.suffix.lower() in FORBIDDEN or path.name == '.env' or path.name.startswith('.env.')]
        self.assertEqual(bad, [])

    def test_common_sensitive_patterns_metadata_only(self):
        found = []
        for path, rel in public_files():
            if path.suffix.lower() == '.png':
                self.assertTrue(path.read_bytes().startswith(bytes([0x89]) + b'PNG'), str(rel))
                continue
            text = path.read_text(encoding='utf-8-sig')
            for name, pattern in PATTERNS.items():
                for match in pattern.finditer(text):
                    found.append((str(rel), text.count('\n', 0, match.start()) + 1, name))
        self.assertEqual(found, [], 'potential sensitive content: paths/line/rule only')

    def test_no_privileged_workflow_or_secret_access(self):
        for path in (ROOT / '.github' / 'workflows').glob('*.yml'):
            text = path.read_text(encoding='utf-8')
            self.assertNotIn('pull_' + 'request_target', text)
            self.assertNotIn('secrets' + '.', text)
            self.assertIn('contents: read', text)
    def test_historical_vm_evidence_uses_nonidentifying_aliases(self):
        text = (ROOT / 'docs' / 'VM-PROGRESS.md').read_text(encoding='utf-8')
        self.assertNotRegex(text, r'(?:…|\.\.\.)\d{4,}')
        self.assertIn('Follower A', text)
        self.assertIn('Follower B', text)

    def test_local_markdown_links_resolve(self):
        docs = (
            'README.md',
            'README.en.md',
            'README.zh-HK.md',
            'README.ja.md',
            'README.ko.md',
            'docs/SAFETY-HOLD.md',
            'docs/KNOWN-ISSUES.md',
        )
        for rel in docs:
            with self.subTest(doc=rel):
                broken = find_broken_local_markdown_links(ROOT / rel)
                self.assertEqual(broken, [], '%s has broken local links: %r' % (rel, broken))
        # Negative cases prove the link checker catches missing targets and repo-root escapes.
        bad_missing = find_broken_local_markdown_links(
            ROOT / 'README.en.md',
            text='See [missing](docs/DOES-NOT-EXIST.md#section) and [ok](docs/SAFETY-HOLD.md).',
        )
        self.assertEqual(bad_missing, [('docs/DOES-NOT-EXIST.md#section', 'missing-file')])
        bad_escape = find_broken_local_markdown_links(
            ROOT / 'README.en.md',
            text='See [escape](../../outside-repo.md).',
        )
        self.assertEqual(bad_escape, [('../../outside-repo.md', 'escapes-repo-root')])

    def test_standard_installer_contract(self):
        script = (ROOT / 'scripts/install.ps1').read_text()
        for value in ('SupportsShouldProcess', 'NinjaDocs', 'Remove', 'KINFX-backups', 'yyyyMMdd-HHmmss',
                      '[IO.File]::Replace', '[IO.File]::Copy($source, $temp', 'function Get-Sha256',
                      '[System.Security.Cryptography.SHA256]::Create()', '[System.IO.File]::OpenRead($Path)',
                      r'NinjaTrader\.NinjaScript\.AddOns\.Kinfx', 'Restore verification failed'):
            self.assertIn(value, script)
        for value in ('#define', 'DashboardSafety', 'sim-allow.txt', 'Get-FileHash'):
            self.assertNotIn(value, script)
        self.assertFalse((ROOT / 'scripts/install-simtest.ps1').exists())

    @unittest.skipUnless(__import__('sys').platform == 'win32', 'Windows PowerShell installer integration')
    def test_windows_install_upgrade_duplicate_whatif_remove(self):
        import tempfile
        import subprocess
        with tempfile.TemporaryDirectory() as directory:
            home = Path(directory)
            dest = home / 'bin/Custom/AddOns/KINFXTradeCopier.cs'
            dest.parent.mkdir(parents=True)

            def install(*args, ok=True):
                run = subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-ExecutionPolicy',
                                      'Bypass', '-File', str(ROOT / 'scripts/install.ps1'),
                                      '-NinjaDocs', directory, *args], capture_output=True)
                self.assertEqual(ok, run.returncode == 0, run.stderr)

            install('-WhatIf')
            self.assertFalse(dest.exists())
            install()
            source = (ROOT / 'src/AddOns/KINFXTradeCopier.cs').read_bytes()
            self.assertEqual(source, dest.read_bytes())
            duplicate = dest.with_name('duplicate.cs')
            duplicate.write_bytes(source)
            install(ok=False)
            duplicate.unlink()
            dest.write_bytes(b'prior version')
            install()
            self.assertEqual(source, dest.read_bytes())
            install('-Remove', '-WhatIf')
            self.assertTrue(dest.exists())
            install('-Remove')
            self.assertFalse(dest.exists())
            self.assertCountEqual([b'prior version', source],
                                  [p.read_bytes() for p in (home / 'KINFX-backups').glob('*.cs.bak')])
            self.assertEqual([], list(dest.parent.iterdir()))

    def test_readmes_match_standard_build(self):
        for suffix in ('', '.en', '.zh-HK', '.ja', '.ko'):
            doc = (ROOT / ('README' + suffix + '.md')).read_text(encoding='utf-8')
            for required in ('8.1.9.3', 'MIT', 'Dry Run', 'Sim', 'Eval', 'Funded', 'Live',
                             'scripts/install.ps1', 'NinjaScript Editor', 'F5', 'docs/BUILD.md'):
                self.assertIn(required, doc)
            self.assertEqual(['1', '2', '3', '4', '5'], re.findall(r'^(\d+)\. ', doc, re.M))
            self.assertNotRegex(doc, r'sim-allow|SIM TEST|KINFX_SIM|install-simtest')
        self.assertEqual((ROOT / 'README.md').read_bytes(), (ROOT / 'README.zh-HK.md').read_bytes())

    def test_obsidian_resources_and_ui_translation_keys(self):
        import json
        text = (ROOT / 'src/AddOns/KINFXTradeCopier.cs').read_text(encoding='utf-8')
        view = text.split('public sealed class AccountRow', 1)[1]
        for required in ('CopierTheme', 'ControlFactory', 'AccountEditorDialog', 'BulkApplyDialog',
                         'ReconciliationDialog', 'Skin<ScrollBar>', 'Skin<ContextMenu>', 'Skin<ToolTip>',
                         'Skin<TabControl>', 'Choice<CheckBox>', 'Choice<RadioButton>', 'Node<Popup>',
                         'Skin<DataGridRow>', '#E7BC67', '#0B0D10', '#42D6A0'):
            self.assertIn(required, view)
        self.assertNotIn('#00514C5C', view)
        self.assertNotIn('RiskGrid', view)
        keys = {row['en'] for row in json.loads((ROOT / 'i18n/strings.json').read_text(encoding='utf-8'))}
        self.assertFalse(list((ROOT / 'i18n').glob('strings.wp*.json')))
        for raw in re.findall(r'(?:Lang\.[TF]|Check|Heading|Button|Input|Combo|Field|Page|ActionButton|EditButton)\(("(?:[^"\\]|\\.)*")', view):
            label = json.loads(raw)
            if label not in ('KINFX / Trade Copier', '{0}: {1}'):
                self.assertIn(label, keys)

    def test_tour_uses_synthetic_accounts_and_repository_runner(self):
        tour = (ROOT / 'docs/screenshots/Tour.cs').read_text(encoding='utf-8')
        self.assertIn('BulkUiTests.Sample', tour)
        self.assertNotIn('Account.All', tour)
        self.assertTrue(all('"' + name + '"' in tour for name in ('monitor', 'settings', 'logs', 'issues')))
        self.assertIn('scripts/offline.py ui', (ROOT / 'scripts/runui.sh').read_text())
        self.assertIn('[STAThread]', (ROOT / 'tests/UiTestRunner.cs').read_text())
