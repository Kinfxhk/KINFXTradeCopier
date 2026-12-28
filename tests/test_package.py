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

SAFETY_HOLD_OVERCLAIM_PATTERNS = (
    ('contradicted-simtest-scope-refusal', re.compile(
        r'one\s+live\s+or\s+unknown\s+account\s+in\s+a\s+start\s*/\s*flatten\s+scope\s+refuses\s+the\s+whole\s+request',
        re.IGNORECASE)),
    ('unconditional-live-rejection-overclaim', re.compile(
        r'\b(?:any|every|all)\s+(?:live|funded|unknown)(?:\s*(?:/|or)\s*(?:live|funded|unknown))?\s+accounts?\s+'
        r'(?:is|are)\s+(?:unconditionally|always|reliably)\s+(?:blocked|rejected|refused|verified)\b',
        re.IGNORECASE)),
    ('every-account-provider-verified-overclaim', re.compile(
        r'\b(?:any|every|all)\s+accounts?\s+(?:is|are)\s+(?:reliably\s+|unconditionally\s+)?'
        r'verified\s+by\s+(?:the\s+)?provider\b',
        re.IGNORECASE)),
    ('simtest-isolation-or-provider-verification-overclaim', re.compile(
        r'\b(?:sim-allow\.txt|allow-?list|operator\s+(?:manual\s+)?(?:name\s+)?(?:confirmation|attestation)|'
        r'(?:special\s+)?sim\s*test\s+build)\b[^.\n]{0,120}\b(?:is|provides?|guarantees?)\s+'
        r'(?!not\b)(?:\*\*)?(?:reliable\s+)?(?:provider\s+verification|live[- ]account\s+isolation)\b',
        re.IGNORECASE)),
    ('unqualified-assembly-guard-overclaim', re.compile(
        r'`?CopierEngine\.Start`?\s+and\s+`?CopierEngine\.Flatten`?\s+'
        r'begin\s+with\s+an\s+unconditional\s+assembly-object\s+identity\s+comparison',
        re.IGNORECASE)),
    ('zh-reliable-verification-overclaim', re.compile(
        r'(?:任何帳戶|所有帳戶|任何\s*Live\s*或未知帳戶)[^。\n]{0,40}'
        r'(?:均經可靠驗證|一定被拒|無條件(?:拒絕|攔截|驗證))')),
)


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


def validate_safety_hold_text(text):
    """Validate default-build vs simtest-build distinction and reject overclaims in docs/SAFETY-HOLD.md."""
    errors = []
    rows = [line for line in text.splitlines() if line.lstrip().startswith('|')]
    has_default_row = any(
        'default source build' in line.lower() and 'kinfx_sim_test' in line.lower()
        and 'full production hold' in line.lower()
        for line in rows
    )
    has_simtest_row = any(
        'simtest' in line.lower() and 'kinfx_sim_test' in line.lower()
        and 'not accepted' in line.lower() and 'not provider verification' in line.lower()
        for line in rows
    )
    if not has_default_row:
        errors.append('missing default source build matrix row')
    if not has_simtest_row:
        errors.append('missing special simtest build matrix row')

    required_checks = (
        ('default-hold-scope', r'Trading is DISABLED for ALL providers[\s\S]{0,160}default source build'),
        ('default-start-flatten-guard', r'only to the default source\s+build[\s\S]{0,160}`KINFX_SIM_TEST` undefined'),
        ('simtest-not-provider-verification', r'NOT provider verification and NOT reliable live-account isolation'),
        ('funded-live-strictly-prohibited', r'strictly prohibited'),
    )
    for label, pattern in required_checks:
        if not re.search(pattern, text, re.IGNORECASE):
            errors.append('missing required safety-hold clause: ' + label)

    for label, pattern in SAFETY_HOLD_OVERCLAIM_PATTERNS:
        if pattern.search(text):
            errors.append('overclaim detected: ' + label)
    return errors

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

    def test_progress_block_in_readmes_matches_progress_json(self):
        import subprocess, sys
        result = subprocess.run([sys.executable, '-B', str(ROOT / 'scripts' / 'progress.py'), '--check'],
                                capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_progress_scoring_never_credits_offline_as_real(self):
        import importlib.util
        spec = importlib.util.spec_from_file_location('progress', ROOT / 'scripts' / 'progress.py')
        mod = importlib.util.module_from_spec(spec); spec.loader.exec_module(mod)
        data = mod.load()
        for item in data['items']:
            self.assertIn(item['level'], (0, 1, 2, 3))
            self.assertTrue(item['evidence'].strip(), item['id'])
        # Readiness requires the complete reviewed gate inventory, even in a toy fixture.
        fake = {
            'safety_gates': [
                {'id': identifier, 'status': 'accepted', 'targets': ['demo', 'prop'],
                 'evidence': 'synthetic fixture only'}
                for identifier in ('issue-3', 'issue-4', 'issue-7', 'issue-9')
            ],
            'items': [
                {'id': identifier, 'weight': 10, 'level': 2, 'must': True,
                 'targets': ['demo', 'prop'], 'group': 'g', 'en': 'e', 'zh': 'z',
                 'evidence': 'synthetic fixture only'}
                for identifier in ('copy_core', 'ratio_cap', 'exit_nolock', 'flat_one',
                                   'flat_all', 'protect_tpsl', 'locks', 'disconnect',
                                   'partial_fill', 'frontier', 'isolation', 'scale_real',
                                   'risk_limits', 'package')
            ],
        }
        s = mod.score(fake, 'demo')
        self.assertEqual(s['percent'], 50.0)
        self.assertFalse(s['ready'])
        for item in fake['items']:
            item['level'] = 3
        self.assertTrue(mod.score(fake, 'demo')['ready'])
        self.assertEqual(mod.score(fake, 'demo')['percent'], 100.0)

    def test_quickstart_commands_and_paths_are_exact(self):
        names = ('README.md', 'README.en.md', 'README.zh-HK.md', 'README.ja.md', 'README.ko.md')
        for name in names:
            text = (ROOT / name).read_text(encoding='utf-8')
            self.assertIn('scripts\\install-simtest.ps1', text, name)
            self.assertNotIn('scripts\\\\install-simtest', text, name)
            self.assertIn('templates\\KINFXTradeCopier\\sim-allow.txt', text, name)
            self.assertIn('DRY RUN', text, name)
            self.assertNotIn('git checkout release-candidate', text, name)
        self.assertTrue((ROOT / 'scripts' / 'install-simtest.ps1').is_file())

    def test_install_simtest_ps1_parses_in_powershell(self):
        import os, shutil, subprocess
        ps = shutil.which('powershell.exe')
        if not ps:
            self.skipTest('powershell.exe not available')
        env = dict(os.environ, KINFX_PS1=str(ROOT / 'scripts' / 'install-simtest.ps1'))
        cmd = (
            "$t = $null; $e = $null; "
            "$null = [System.Management.Automation.Language.Parser]::ParseFile($env:KINFX_PS1, [ref]$t, [ref]$e); "
            "if ($e.Count -gt 0) { [Console]::Error.WriteLine(($e | Out-String)); exit 1 }"
        )
        result = subprocess.run([ps, '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', cmd],
                                env=env, capture_output=True, text=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_license_and_alpha_boundary_are_present(self):
        self.assertIn('MIT License', (ROOT / 'LICENSE').read_text(encoding='utf-8'))
        # The landing page is Chinese only (2026-10-15); its English twin is README.en.md.
        readme = (ROOT / 'README.en.md').read_text(encoding='utf-8')
        self.assertIn('TRADING DISABLED', readme)
        self.assertIn('not a C# engine implementation', readme)
        landing = (ROOT / 'README.md').read_text(encoding='utf-8')
        self.assertIn('預設版已停用交易', landing)
        self.assertIn('SPEC 不是 C# 引擎實作', landing)

    def test_synthetic_screenshot_provenance(self):
        for name, terms in (
            ('README.md', ('合成 DEMO', '虛構帳戶與數值', '並非 NinjaTrader／provider 交易證據')),
            ('README.en.md', ('synthetic DEMO', 'fake accounts and numbers', 'not NinjaTrader/provider transaction evidence')),
            ('README.zh-HK.md', ('合成 DEMO', '虛構帳戶與數值', '並非 NinjaTrader／provider 交易證據')),
            ('README.ja.md', ('合成 DEMO', '架空の口座と数値', 'NinjaTrader／provider の取引証拠ではありません')),
            ('README.ko.md', ('합성 DEMO', '가상 계좌와 수치', 'NinjaTrader／provider 거래 증거가 아닙니다')),
        ):
            text = (ROOT / name).read_text(encoding='utf-8')
            for term in terms:
                self.assertIn(term, text, name)
            self.assertIn('docs/screenshots/Screenshots.cs', text, name)
        for name in ('DEVELOPERS.md', 'DEVELOPERS.zh-HK.md'):
            text = (ROOT / 'docs' / name).read_text(encoding='utf-8')
            for link in ('screenshots/1-copy.png', 'screenshots/2-risk.png',
                         'screenshots/3-logs.png', 'screenshots/Screenshots.cs',
                         '../src/AddOns/KINFXTradeCopier.cs'):
                self.assertIn(link, text, name)
                self.assertTrue((ROOT / 'docs' / link).is_file(), link)

    def test_readme_rehearsal_cleanup_precedes_stop(self):
        for name, heading, connected, clean, cleanup, detached, scope in (
            ('README.en.md', '## First run', 'connected', 'zero position and no working orders',
             'cancel working leader orders and close the leader position using native NinjaTrader',
             'Only after the session is detached', 'Add followers only while stopped'),
            # Written Chinese uses the UI words (主帳戶 / 停止 / 開始 / 跟單帳戶), review 5 2026-10-17.
            ('README.md', '## 第一次使用', '已連線', '持倉為零且沒有掛單',
             '使用 NinjaTrader 原生工具取消主帳戶掛單並平掉主帳戶持倉',
             '只有在工作階段已解除連接後', '僅在停止時新增跟單帳戶'),
            ('README.zh-HK.md', '## 第一次使用', '已連線', '持倉為零且沒有掛單',
             '使用 NinjaTrader 原生工具取消主帳戶掛單並平掉主帳戶持倉',
             '只有在工作階段已解除連接後', '僅在停止時新增跟單帳戶'),
            ('README.ja.md', '## 初回の使い方', '接続済み', 'ポジションはゼロで、未約定の注文はありません',
             'NinjaTrader の標準機能で Leader の未約定注文を取り消し、Leader のポジションを決済してから',
             'セッションの接続が解除された後にのみ', '停止中にのみフォロワーを追加'),
            ('README.ko.md', '## 처음 사용', '연결됨', '포지션은 0이고 미체결 주문은 없습니다',
             'NinjaTrader 기본 화면에서 Leader의 미체결 주문을 취소하고 Leader 포지션을 청산한 뒤',
             '세션 연결이 해제된 뒤에만', '중지 상태에서만 팔로워를 추가'),
        ):
            text = (ROOT / name).read_text(encoding='utf-8')
            first_run = text.split(heading, 1)[1].split('![', 1)[0]
            for term in (connected, clean, cleanup, detached, scope):
                self.assertIn(term, first_run, name)
            zh = name in ('README.md', 'README.zh-HK.md')
            stop, start = ('按**停止**', '開始') if zh else ('**Stop**', 'Start')
            self.assertLess(first_run.index(cleanup), first_run.index(stop), name)
            self.assertLess(first_run.index(detached), first_run.index(scope), name)
            self.assertIn(start, first_run[first_run.index(scope):], name)

    def test_readme_allowlist_reload_contract(self):
        for name, terms in (
            ('README.md', ('先建立資料夾', '不會建立此資料夾', '靜態初始化', '重新啟動 NinjaTrader', '僅按 F5')),
            ('README.en.md', ('Create the directory first', 'does not create this directory',
                              'static initialization', 'restart NinjaTrader', 'Pressing F5 alone')),
            ('README.zh-HK.md', ('先建立資料夾', '不會建立此資料夾',
                               '靜態初始化', '重新啟動 NinjaTrader', '僅按 F5')),
            ('README.ja.md', ('先にフォルダーを作成', 'このフォルダーは作成しません',
                              '静的初期化', 'NinjaTrader を再起動', 'F5 だけでは')),
            ('README.ko.md', ('먼저 폴더를 만드십시오', '이 폴더를 만들지 않습니다',
                              '정적 초기화', 'NinjaTrader를 다시 시작', 'F5만 누르는 것')),
        ):
            text = (ROOT / name).read_text(encoding='utf-8')
            for term in terms:
                self.assertIn(term, text, name)

    def test_historical_vm_evidence_uses_nonidentifying_aliases(self):
        text = (ROOT / 'docs' / 'VM-PROGRESS.md').read_text(encoding='utf-8')
        self.assertNotRegex(text, r'(?:…|\.\.\.)\d{4,}')
        self.assertIn('Follower A', text)
        self.assertIn('Follower B', text)

    def test_current_candidate_is_not_historical_acceptance(self):
        for name, terms in (
            ('README.md', ('目前源碼尚未驗收', '歷史檢查清單', '並非發佈就緒百分比')),
            ('README.en.md', ('current source is not accepted', 'historical checklist', 'not a release-readiness percentage')),
            ('README.zh-HK.md', ('目前源碼尚未驗收', '歷史檢查清單', '並非發佈就緒百分比')),
            ('README.ja.md', ('現在のソースは受け入れられていません', '過去のチェックリスト', 'リリース準備の割合ではありません')),
            ('README.ko.md', ('현재 소스는 수용되지 않았습니다', '과거 체크리스트', '릴리스 준비 비율이 아닙니다')),
        ):
            text = (ROOT / name).read_text(encoding='utf-8')
            for term in terms:
                self.assertIn(term, text, name)
        self.assertNotIn('成就', (ROOT / 'README.md').read_text(encoding='utf-8'))
        self.assertNotIn('成就', (ROOT / 'README.zh-HK.md').read_text(encoding='utf-8'))
        for name in ('README.md', 'README.zh-HK.md'):
            text = (ROOT / name).read_text(encoding='utf-8')
            for token in ('唔', '嘅', '咗', '冇', '喺', '哋', '嚟', '咩', '嗰'):
                self.assertNotIn(token, text, '%s contains colloquial %s' % (name, token))
        landing = (ROOT / 'README.md').read_text(encoding='utf-8')
        # Chinese first (user request 2026-10-15): the landing page is written Chinese only, the interface tour comes
        # right after the status table, and every other language is one click away.
        for heading in ('## Can I use it?', '### Progress:', '## First run'):
            self.assertNotIn(heading, landing)
        self.assertLess(landing.index('## 可以用嗎？'), landing.index('## 介面導覽'))
        self.assertLess(landing.index('## 介面導覽'), landing.index('## 安裝'))
        for link in ('README.en.md', 'README.ja.md', 'README.ko.md'):
            self.assertIn('](%s)' % link, landing)
        # README.zh-HK.md keeps old links working and must not drift from the landing page.
        self.assertEqual((ROOT / 'README.zh-HK.md').read_bytes(), (ROOT / 'README.md').read_bytes())

    def test_interface_tour_images_exist_and_are_explained(self):
        for name, lang, numbered in (('README.md', 'zh', True), ('README.en.md', 'en', True),
                                     ('README.ja.md', 'ja', True), ('README.ko.md', 'ko', True)):
            text = (ROOT / name).read_text(encoding='utf-8')
            for tab in ('monitor', 'settings', 'logs', 'issues'):
                link = 'docs/screenshots/tour-%s-%s.png' % (tab, lang)
                self.assertIn('](%s)' % link, text, name)
                self.assertTrue((ROOT / link).read_bytes().startswith(bytes([0x89]) + b'PNG'), link)
            if numbered:
                # One table row per numbered marker drawn by docs/screenshots/Tour.cs (13 on Monitor, 8 on Settings).
                rows = [l for l in text.splitlines() if l.startswith('| ') and l.split('|')[1].strip().isdigit()]
                self.assertEqual([int(l.split('|')[1]) for l in rows], list(range(1, 14)) + list(range(1, 9)), name)
                self.assertIn('docs/screenshots/Tour.cs', text, name)
        self.assertTrue((ROOT / 'docs' / 'screenshots' / 'Tour.cs').is_file())
        tour = (ROOT / 'docs' / 'screenshots' / 'Tour.cs').read_text(encoding='utf-8')
        # The renderer's numbered comments are the marker list; the README tables above must match them.
        body = tour.split('[STAThread]', 1)[1]
        monitor = body.split('"tour-monitor-"', 1)[1].split('"tour-settings-"', 1)[0]
        settings = body.split('"tour-settings-"', 1)[1].split('"tour-logs-"', 1)[0]
        self.assertEqual(re.findall(r'// (\d+) ', monitor), [str(i) for i in range(1, 14)])
        self.assertEqual(re.findall(r'// (\d+) ', settings), [str(i) for i in range(1, 9)])
        for old in ('tour-copy-', 'tour-risk-'):
            for name in ('README.md', 'README.en.md', 'README.ja.md', 'README.ko.md'):
                self.assertNotIn(old, (ROOT / name).read_text(encoding='utf-8'), name)
        for name in ('DEVELOPERS.md', 'DEVELOPERS.zh-HK.md'):
            text = (ROOT / 'docs' / name).read_text(encoding='utf-8')
            for term in ('d70b8a49ceeb87e2207fe5c9811203723ea7f0edae90d18ebeab334a10e210a5',
                         '20dc6707c9e6', 'ExplicitManualFlatReconciliationAvailable',
                         'AcknowledgeFlattenConfirmed', '#22', '#9'):
                self.assertIn(term, text, name)

    def test_readmes_describe_the_current_build(self):
        # The README is the manual (user request 2026-10-17): every language explains the four-tab interface, says the release
        # zip is the v0.3.2 release of this interface (2026-10-21), lists the settings files the source really writes and explains email alerts.
        src = (ROOT / 'src' / 'AddOns' / 'KINFXTradeCopier.cs').read_text(encoding='utf-8-sig')
        files = ('sim-allow.txt', 'last-workspace.xml', 'risk-latches.xml', 'columns.txt', 'confirm-prefs.txt',
                 'notify.txt', 'language.txt', 'instruments-recent.txt', 'display.json')
        for f in files:
            self.assertTrue('"%s"' % f in src, 'source no longer writes ' + f)
        for code in ('"logs"', '"kinfx-"', 'TimeSpan.FromMinutes(10)', 'PerHour=20'):
            self.assertTrue(code in src, 'source changed: ' + code)
        for name, terms in (
            ('README.md', ('監察', '設定', '日誌', '問題', 'v0.3.2-simtest-alpha', '恢復新進場', '重新跟隨', '電郵提醒', '整筆略過', '每 10 分鐘最多 1 封')),
            ('README.en.md', ('Monitor', 'Settings', 'Logs', 'Issues', 'v0.3.2-simtest-alpha', 'Resume new entries', 'Re-follow',
                              'Email alerts', 'skipped entirely', 'every 10 minutes')),
            ('README.ja.md', ('モニター', '設定', 'ログ', '問題', 'v0.3.2-simtest-alpha', '新規エントリーを再開', '再フォロー', 'メール通知',
                              '丸ごと見送られ', '10 分に 1 通')),
            ('README.ko.md', ('모니터', '설정', '로그', '문제', 'v0.3.2-simtest-alpha', '신규 진입 재개', '다시 팔로우', '이메일 알림',
                              '통째로 건너뛰며', '10분에 1통')),
        ):
            text = (ROOT / name).read_text(encoding='utf-8')
            for term in terms + files + ('kinfx-yyyyMMdd.log', 'Share services', 'KINFX-backups'):
                self.assertTrue(term in text, '%s lacks %s' % (name, term))
            # Old tab names must not come back as instructions.
            for old in ('Risk tab', 'Copy tab', '風控分頁', '跟單分頁', 'リスクタブ', '리스크 탭', '![Copy', 'v0.2.1-simtest-alpha'):
                self.assertFalse(old in text, '%s still says %s' % (name, old))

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

    def test_all_five_readmes_enforce_hold_and_funded_live_prohibition(self):
        expectations = (
            ('README.md',
             ('預設版已停用交易', 'Funded／實盤帳戶：嚴格禁止使用', '預設源碼版', '特殊 `SIM TEST` 版',
              '全面安全封鎖', '未經接受／未經驗證', '不是** provider 驗證', '不是**可靠的實盤隔離',
              '嚴格禁止用於 Funded', 'docs/SAFETY-HOLD.md'),
             ('不建議**用於實盤',)),
            ('README.zh-HK.md',
             ('預設版已停用交易', 'Funded／實盤帳戶：嚴格禁止使用', '預設源碼版', '特殊 `SIM TEST` 版',
              '全面安全封鎖', '未經接受／未經驗證', '不是** provider 驗證', '不是**可靠的實盤隔離',
              '嚴格禁止用於 Funded', 'docs/SAFETY-HOLD.md'),
             ('不建議**用於實盤',)),
            ('README.en.md',
             ('TRADING DISABLED in the default build', 'Funded and live accounts: strictly prohibited',
              'Default source build', 'Special `SIM TEST` build', 'Full production hold',
              'Not accepted / not verified', '**not** provider verification',
              '**not** reliable live-account isolation', 'Strictly prohibited on funded / live accounts',
              'docs/SAFETY-HOLD.md'),
             ('not recommended** for live',)),
            ('README.ja.md',
             ('既定ビルドでは取引が無効です', 'Funded／ライブ口座：厳禁（使用禁止）', '既定ソースビルド',
              '特殊 `SIM TEST` ビルド', '全面的な安全ホールド', '未受入／未検証',
              'provider の検証ではなく', '信頼できるライブ口座の隔離でもありません',
              'Funded／ライブ口座での使用は厳禁', 'docs/SAFETY-HOLD.md'),
             ('推奨しません',)),
            ('README.ko.md',
             ('기본 빌드에서는 거래가 비활성화되어 있습니다', 'Funded／실계좌: 엄격히 사용 금지', '기본 소스 빌드',
              '특수 `SIM TEST` 빌드', '전면 안전 보류', '미수용／미검증',
              'provider 검증이 아니며', '신뢰할 수 있는 실계좌 격리도 아닙니다',
              'Funded／실계좌 사용은 엄격히 금지', 'docs/SAFETY-HOLD.md'),
             ('권장하지 않습니다',)),
        )
        for name, required, forbidden in expectations:
            text = (ROOT / name).read_text(encoding='utf-8')
            with self.subTest(readme=name):
                for term in required:
                    self.assertIn(term, text, '%s missing required safety warning: %s' % (name, term))
                for term in ('Simulator', 'Playback', 'KINFX_SIM_TEST', 'sim-allow.txt'):
                    self.assertIn(term, text, '%s missing build/scope term: %s' % (name, term))
                for term in forbidden:
                    self.assertNotIn(term, text, '%s still uses softened live wording: %s' % (name, term))

    def test_safety_hold_distinguishes_builds_and_rejects_overclaims(self):
        text = (ROOT / 'docs' / 'SAFETY-HOLD.md').read_text(encoding='utf-8')
        self.assertEqual(validate_safety_hold_text(text), [])

    def test_safety_hold_overclaim_validator_catches_negative_samples(self):
        baseline = (ROOT / 'docs' / 'SAFETY-HOLD.md').read_text(encoding='utf-8')
        self.assertEqual(validate_safety_hold_text(baseline), [])
        negative_samples = (
            ('old-contradiction',
             baseline + '\nThe provider is re-read and one Live or unknown account in a Start / Flatten scope refuses the whole request.\n',
             'overclaim detected: contradicted-simtest-scope-refusal'),
            ('all-builds-unconditional-live-block',
             baseline + '\nEvery live or unknown account is unconditionally blocked by provider verification in all builds.\n',
             'overclaim detected: unconditional-live-rejection-overclaim'),
            ('every-account-provider-verified',
             baseline + '\nEvery account is reliably verified by the provider before dispatch.\n',
             'overclaim detected: every-account-provider-verified-overclaim'),
            ('simtest-reliable-isolation',
             baseline + '\nThe special simtest build provides reliable live-account isolation using sim-allow.txt.\n',
             'overclaim detected: simtest-isolation-or-provider-verification-overclaim'),
            ('unqualified-assembly-guard',
             baseline + '\n`CopierEngine.Start` and `CopierEngine.Flatten` begin with an unconditional assembly-object identity comparison.\n',
             'overclaim detected: unqualified-assembly-guard-overclaim'),
            ('zh-overclaim',
             baseline + '\n任何帳戶均經可靠驗證，實盤帳戶一定被拒。\n',
             'overclaim detected: zh-reliable-verification-overclaim'),
        )
        for name, sample, expected_error in negative_samples:
            with self.subTest(sample=name):
                errors = validate_safety_hold_text(sample)
                self.assertIn(expected_error, errors, 'validator missed %s; got %r' % (name, errors))
        # Removing the build comparison matrix must also fail validation.
        without_matrix = '\n'.join(
            line for line in baseline.splitlines() if not line.lstrip().startswith('|')
        )
        matrix_errors = validate_safety_hold_text(without_matrix)
        self.assertIn('missing default source build matrix row', matrix_errors)
        self.assertIn('missing special simtest build matrix row', matrix_errors)

    def test_known_issues_triages_open_issues_without_overclaiming(self):
        text = (ROOT / 'docs' / 'KNOWN-ISSUES.md').read_text(encoding='utf-8')
        self.assertIn('## Open issues triage (9 open issues)', text)
        for issue_num in (1, 4, 6, 7, 8, 9, 10, 11, 12):
            self.assertIn('https://github.com/Kinfxhk/KINFXTradeCopier/issues/%d' % issue_num, text)
        for phrase in (
            'no Windows or NinjaTrader 8 acceptance is claimed',
            'Decided policy',
            'preserve',
            'Still-unaccepted downstream isolation & recovery verification',
            'ExplicitManualFlatReconciliationAvailable',
            'AcknowledgeFlattenConfirmed',
            'only stores preference/configuration',
            'does NOT provide verified automated divergence flattening',
            'SAFETY-HOLD.md',
        ):
            self.assertIn(phrase, text, 'docs/KNOWN-ISSUES.md missing triage clause: ' + phrase)

if __name__ == '__main__':
    unittest.main(verbosity=2)
