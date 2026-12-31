"""Safe offline verification. Uses Python's standard library only."""
from pathlib import Path, PurePosixPath
import re
import sys
import argparse
import hashlib
import importlib.util
import json
import os
import subprocess
import uuid

sys.dont_write_bytecode = True
# Works via direct script execution and importlib-based portable tests.
_spec = importlib.util.spec_from_file_location('pe_audit', Path(__file__).with_name('pe_audit.py'))
_pe = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_pe)
metadata = _pe.metadata
FRAMEWORK = ('mscorlib', 'System', 'System.Core', 'System.Xml', 'System.Xml.Linq')
TOOLING = ('Microsoft.CodeAnalysis', 'Microsoft.CodeAnalysis.CSharp', 'System.Collections.Immutable',
           'System.Reflection.Metadata', 'System.Memory', 'System.Runtime.CompilerServices.Unsafe',
           'System.Buffers', 'System.Threading.Tasks.Extensions', 'System.Numerics.Vectors',
           'System.Text.Encoding.CodePages', 'System.ValueTuple')


def require_windows(platform=None):
    if (sys.platform if platform is None else platform) != 'win32':
        raise ValueError('Windows .NET Framework is required; use verify on other platforms')


def scan_public(files):
    """Heuristic public-tree guard; never return matched content."""
    findings = []
    for name, data in sorted(files.items()):
        if any(part in ('.git', '.artifacts', '__pycache__') for part in PurePosixPath(name).parts):
            continue
        reason = None
        if Path(name).suffix.lower() in ('.dll', '.exe', '.pdb', '.pfx', '.key', '.pem', '.zip') or data.startswith((b'MZ', b'\x7fELF')):
            reason = 'binary-or-private-key'
        else:
            text = data.decode('utf-8', errors='replace')
            if re.search(r'(?i)(?:[a-z]:[\\/]+Users[\\/]+|/(?:home|Users)/)[a-z0-9_.-]+', text):
                reason = 'absolute-user-path'
            elif re.search(r'(?i)(?:api[_-]?key|password|access[_-]?token|client[_-]?secret)\s*[=:]\s*[\"\']?[a-z0-9_+/-]{16,}', text) or re.search(r'(?:gh[pousr]_[a-zA-Z0-9]{20,}|-----BEGIN [A-Z ]*PRIVATE KEY-----)', text):
                reason = 'possible-credential'
        if reason:
            findings.append({'path': name, 'reason': reason})
    return findings

ROOT = Path(__file__).resolve().parents[1]
SOURCE = Path('src/AddOns/KINFXTradeCopier.cs')
PURE_BEGIN = '// BEGIN KINFX PURE\n'
PURE_END = '// END KINFX PURE\n'
ENGINE_END = '    public sealed class AccountRow : INotifyPropertyChanged'


def extract(text, mode):
    """Keep exact marked code, refusing ambiguous or missing boundaries."""
    for marker in (PURE_BEGIN, PURE_END):
        if text.count(marker.rstrip('\n')) != 1 or marker not in text:
            raise ValueError('extraction boundary missing or duplicated')
    start = text.index(PURE_BEGIN) + len(PURE_BEGIN)
    end = text.index(PURE_END)
    if mode == 'engine':
        if text.count(ENGINE_END) != 1:
            raise ValueError('engine boundary missing or duplicated')
        end = text.index(ENGINE_END)
    if end <= start or mode not in ('pure', 'engine'):
        raise ValueError('invalid extraction mode or boundary order')
    return text[start:end]


def digest(data):
    return hashlib.sha256(data).hexdigest()


def case_names(text):
    return re.findall(r'\bstatic\s+void\s+([A-Za-z_]\w*)\s*\(\s*\)\s*\{', text)


class ManifestError(ValueError):
    pass


FIXTURES = {'pure': ['RiskTests.cs'], 'engine': ['EngineTests.cs', 'EngineSafetyTests.cs'],
            'independent': ['EngineIndependentReview.cs'],
            'ui': ['BulkUiTests.cs', 'UiTestsWp1.cs', 'UiTestsWp2.cs', 'UiTestsWp3.cs']}


def fixture_manifest(files):
    manifest = {}
    for fixture in sum(FIXTURES.values(), []):
        raw = files.get('tests/' + fixture, b'')
        names = case_names(raw.decode('utf-8-sig'))
        if not names or len(set(names)) != len(names):
            raise ManifestError('empty or duplicate test suite: ' + fixture)
        manifest[fixture] = {'names': names, 'sha256': digest(raw)}
    return manifest


def check_snapshot(report, snapshot):
    if any(not p.is_file() or digest(p.read_bytes()) != report['source_sha256']
           for p in (ROOT / SOURCE, snapshot)):
        raise ManifestError('production source changed during run')
    for name, sha in report.get('repository_inputs', {}).items():
        if not (ROOT / name).is_file() or digest((ROOT / name).read_bytes()) != sha:
            raise ManifestError('repository input changed: ' + name)
    for path, sha in report.get('input_hashes', {}).items():
        if not (snapshot.parent / path).is_file() or digest((snapshot.parent / path).read_bytes()) != sha:
            raise ManifestError('compiled input changed: ' + path)
    expected = []
    for fixture, item in report.get('manifest', {}).items():
        path = ROOT / 'tests' / fixture
        if not path.is_file() or digest(path.read_bytes()) != item['sha256']:
            raise ManifestError('fixture changed: ' + fixture)
        expected.extend((fixture, name) for name in item['names'])
    if report['mode'] not in ('compile', 'tour') and (not expected or expected != [(c['fixture'], c['case']) for c in report['cases']]):
        raise ManifestError('executed case manifest mismatch')


def case_directory(folder, index):
    return folder / ('c' + str(index).zfill(3))


def parser():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('mode', choices=('verify', 'pure', 'engine', 'independent', 'compile', 'ui', 'tour'))
    p.add_argument('--output', type=Path, default=ROOT / 'docs/screenshots', help='tour image directory')
    p.add_argument('--nt-bin', type=Path, help='read-only installed NinjaTrader bin directory')
    p.add_argument('--artifacts-root', type=Path, default=ROOT, help='parent of unique .artifacts/ outputs')
    return p


def new_run(root, mode):
    parent = root.resolve() / '.artifacts'
    if parent.is_symlink():
        raise ValueError('artifact symlink rejected')
    parent.mkdir(parents=True, exist_ok=True)
    run = parent / (mode + '-' + uuid.uuid4().hex)
    run.mkdir()
    return run


def command(cmd, folder, label, timeout=120):
    env = dict(os.environ)
    # Every fixture's persistence and CLR temp path remains inside this run.
    for key in ('TMPDIR', 'TMP', 'TEMP'):
        env[key] = str(folder.resolve())
    try:
        result = subprocess.run([str(x) for x in cmd], cwd=folder, env=env, capture_output=True,
                                timeout=timeout, text=True, errors='replace')
        code, out, err = result.returncode, result.stdout, result.stderr
    except subprocess.TimeoutExpired as ex:
        code, out, err = 124, 'HARNESS_TIMEOUT', str(type(ex).__name__)
    # Raw output stays private, never printed or included in public manifests.
    (folder / (label + '.stdout.txt')).write_text(out, encoding='utf-8')
    (folder / (label + '.stderr.txt')).write_text(err, encoding='utf-8')
    return code


def build_tools(nt_bin, run):
    require_windows()
    nt_bin = nt_bin.resolve(strict=True)
    fw = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319'
    refs = [fw / (n + '.dll') for n in FRAMEWORK]
    compiler_refs = refs + [fw / 'netstandard.dll'] + [nt_bin / (n + '.dll') for n in TOOLING[:3]]
    # Complete tooling reference closure is inspected statically BEFORE any host execution.
    inventory = {}
    todo = list(TOOLING[:3])
    framework_allowed = set(FRAMEWORK) | {'netstandard', 'System.Numerics', 'System.ValueTuple'}
    while todo:
        name = todo.pop()
        if name in inventory:
            continue
        path = nt_bin / (name + '.dll')
        if not path.exists() and name in framework_allowed:
            continue
        info = metadata(path.read_bytes())
        if info['name'] != name:
            raise ValueError('compiler tooling identity mismatch')
        inventory[name] = {'sha256': digest(path.read_bytes()), 'references': info['references'], 'pinvoke_declared': info['pinvoke']}
        for ref in info['references']:
            if ref not in framework_allowed and ref not in TOOLING:
                raise ValueError('unapproved compiler dependency')
            if ref in TOOLING:
                todo.append(ref)
    (run / 'compiler-reference-audit.json').write_text(json.dumps(inventory, indent=2), encoding='utf-8')
    tools = {'nt_bin': nt_bin, 'framework_refs': refs, 'framework': fw, 'run': run}
    for stem, extra in [('CompilerHost', compiler_refs), ('RuntimeAudit', refs)]:
        source = ROOT / 'tests' / (stem + '.cs')
        exe = run / (stem + '.exe')
        cmd = [fw / 'csc.exe', '/nologo', '/noconfig', '/nostdlib+', '/target:exe', '/out:' + str(exe)]
        cmd += ['/r:' + str(p) for p in extra] + [source]
        if command(cmd, run, 'bootstrap-' + stem) != 0:
            raise ValueError('tool bootstrap failed: ' + stem)
        info = metadata(exe.read_bytes())
        allowed = set(FRAMEWORK) if stem == 'RuntimeAudit' else set(FRAMEWORK) | set(TOOLING) | {'netstandard'}
        if not set(info['references']) <= allowed or info['pinvoke']:
            raise ValueError('tool bootstrap metadata rejected')
        tools[stem] = exe
    return tools


def compile_artifact(tools, folder, sources, mode, references=None):
    sources_file, refs_file = folder / 'sources.txt', folder / 'references.txt'
    sources_file.write_text('\n'.join(str(p.resolve()) for p in sources), encoding='utf-8')
    refs_file.write_text('\n'.join(str(p.resolve()) for p in (references or tools['framework_refs'])), encoding='utf-8')
    output = folder / ('artifact.dll' if mode == 'full' else 'artifact.exe')
    cmd = [tools['CompilerHost'], tools['nt_bin'], mode, sources_file, refs_file, output]
    if command(cmd, folder, 'compile') != 0:
        raise ValueError('artifact compilation failed; private diagnostics retained')
    return output


def audit_artifact(tools, folder, exe):
    info = metadata(exe.read_bytes())
    if not set(info['references']) <= set(FRAMEWORK) or info['pinvoke']:
        return False
    return command([tools['RuntimeAudit'], exe], folder, 'audit') == 0


def runtime_status(code):
    return {0: 'PASS', 1: 'FAIL', 3: 'MISMATCH', 124: 'HARNESS_TIMEOUT'}.get(code, 'HARNESS_CRASH')


def execute_case(tools, folder, exe, name):
    # Audit AGAIN immediately before EACH process, even when bytes were audited previously.
    artifact_hash = digest(exe.read_bytes())
    passed = audit_artifact(tools, folder, exe)
    if digest(exe.read_bytes()) != artifact_hash:
        raise ManifestError('artifact changed during audit')
    if not passed:
        return {'case': name, 'exit_code': 2, 'audit_passed': False, 'artifact_sha256': artifact_hash, 'status': 'HARNESS_REJECT'}
    code = command([exe, name], folder, 'runtime', timeout=30)
    return {'case': name, 'exit_code': code, 'audit_passed': True, 'artifact_sha256': artifact_hash,
            'status': runtime_status(code)}


def runner_source(class_name, names):
    expected = ','.join('"' + n + '"' for n in names)
    return '''using System; using System.Reflection; using System.Linq;
class CompilerCaseRunner {
 static int Main(string[] args) {
  try {
   if(args.Length!=1)return 2;
   var expected=new string[]{''' + expected + '''};
   var type=typeof(''' + class_name + ''');
   var cases=type.GetMethods(BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.DeclaredOnly)
       .Where(x=>x.ReturnType==typeof(void)&&x.GetParameters().Length==0&&!x.Name.StartsWith("<")).ToArray();
   if(cases.Length==0||expected.Length!=cases.Length||!cases.All(x=>expected.Contains(x.Name)))return 3;
   var m=cases.SingleOrDefault(x=>x.Name==args[0]);if(m==null)return 3;
   m.Invoke(null,null);Console.WriteLine("PASS "+args[0]);return 0;
  } catch(TargetInvocationException ex) {
   Console.WriteLine("FAIL "+args[0]);System.IO.File.WriteAllText("case-failure.txt",(ex.InnerException??ex).ToString());return 1;
  } catch(Exception ex){System.IO.File.WriteAllText("runner-error.txt",ex.ToString());return 2;}
 }
}'''


def wpf_references(tools):
    fw = tools['framework']
    refs = tools['framework_refs'] + [fw / 'WPF' / (n + '.dll') for n in
                                      ('WindowsBase', 'PresentationCore', 'PresentationFramework')]
    refs += [fw / (n + '.dll') for n in ('System.Xaml', 'System.ComponentModel.DataAnnotations')]
    return refs + [tools['nt_bin'] / (n + '.dll') for n in ('NinjaTrader.Core', 'NinjaTrader.Gui')]


def ui_results(output, expected, code):
    if code not in (0, 1):
        if code == 3:
            raise ManifestError('WPF case discovery mismatch')
        raise ValueError('UI host failed: ' + runtime_status(code))
    cases = []
    for status, suite, name in re.findall(r'^(PASS|FAIL) (\w+)\.(\w+)$', output, re.M):
        cases.append({'fixture': suite + '.cs', 'case': name, 'status': status})
    passed = sum(c['status'] == 'PASS' for c in cases)
    failed = len(cases) - passed
    summary = f'TOTAL pass={passed} fail={failed}'
    if (not cases or expected != [Path(c['fixture']).stem + '.' + c['case'] for c in cases]
            or not output.rstrip().endswith(summary) or code != int(failed > 0)):
        raise ManifestError('incomplete or inconsistent UI results')
    return cases


def run_ui(tools, snapshot, report, args):
    folder = snapshot.parent
    files = {'tests/' + f: (ROOT / 'tests' / f).read_bytes() for f in sum(FIXTURES.values(), [])}
    manifest = fixture_manifest(files)
    report['manifest'] = {f: manifest[f] for f in FIXTURES['ui']}
    report['input_hashes'] = {}

    def stage(relative):
        src = ROOT / relative
        dest = folder / src.name
        dest.write_bytes(src.read_bytes())
        report['input_hashes'][dest.name] = digest(dest.read_bytes())
        report.setdefault('repository_inputs', {})[relative] = report['input_hashes'][dest.name]
        return dest

    host_folder = folder / 'host'
    host_folder.mkdir()
    host = compile_artifact(tools, host_folder, [stage('tests/UiTestRunner.cs')], 'ui-host')
    sources = [snapshot] + [stage('tests/' + f) for f in FIXTURES['ui']]
    if args.mode == 'tour':
        sources += [stage('docs/screenshots/' + f) for f in ('Tour.cs', 'Screenshots.cs')]
    artifact = compile_artifact(tools, folder, sources, 'full', wpf_references(tools))
    report['artifact_sha256'] = digest(artifact.read_bytes())
    report['host_sha256'] = digest(host.read_bytes())
    expected = [Path(f).stem + '.' + n for f, item in report['manifest'].items() for n in item['names']]
    manifest_path = folder / 'cases.txt'
    manifest_path.write_text('\n'.join(expected), encoding='ascii')
    target = args.output.resolve()
    option = '--tour=' + str(target) if args.mode == 'tour' else manifest_path
    code = command([host, tools['nt_bin'], artifact, option], folder, 'ui', timeout=600)
    if digest(artifact.read_bytes()) != report['artifact_sha256'] or digest(host.read_bytes()) != report['host_sha256']:
        raise ManifestError('WPF artifact changed during run')
    output = (folder / 'ui.stdout.txt').read_text(encoding='utf-8')
    if args.mode == 'tour':
        if code or 'TOUR_OK 16' not in output:
            raise ValueError('screenshot rendering failed')
        for page in ('monitor', 'settings', 'logs', 'issues'):
            for lang in ('en', 'zh', 'ja', 'ko'):
                if not (target / f'tour-{page}-{lang}.png').read_bytes().startswith(b'\x89PNG\r\n\x1a\n'):
                    raise ManifestError('missing or invalid tour image')
        print('TOUR_OK 16', target)
    else:
        report['cases'] = ui_results(output, expected, code)
        report['pass'] = sum(c['status'] == 'PASS' for c in report['cases'])
        report['fail'] = len(report['cases']) - report['pass']
        print(output.rstrip())
    report['exit_code'] = code



def verify():
    files = {}
    for p in ROOT.rglob('*'):
        name = p.relative_to(ROOT).as_posix()
        if any(x in ('.git', '.artifacts', '__pycache__') for x in p.relative_to(ROOT).parts):
            continue
        if p.is_symlink():
            raise ValueError('public symlink rejected: ' + name)
        if p.is_file():
            files[name] = p.read_bytes()
    findings = scan_public(files)
    required = [SOURCE.as_posix(), 'tests/CompilerHost.cs', 'tests/RuntimeAudit.cs', 'tests/UiTestRunner.cs', 'docs/screenshots/Tour.cs',
                'docs/screenshots/Screenshots.cs', 'scripts/install.ps1', 'scripts/pe_audit.py']
    findings += [{'path': x, 'reason': 'required-source-missing'} for x in required if x not in files]
    if findings:
        for f in findings:
            print('VERIFY_REJECT', f['path'], f['reason'])
        return 2
    manifest = fixture_manifest(files)
    for name in [SOURCE.as_posix()] + ['tests/' + f for f in manifest]:
        source = files[name].decode('utf-8-sig')
        if re.search(r'(?m)^\s*#\s*(?:define|undef)\b', source):
            raise ValueError('source directive rejected: ' + name)
    text = files[SOURCE.as_posix()].decode('utf-8-sig').replace('\r\n', '\n')
    extract(text, 'pure')
    extract(text, 'engine')
    if (ROOT / SOURCE).read_bytes() != files[SOURCE.as_posix()]:
        raise ManifestError('production source changed during verification')
    print('VERIFY_OK', digest(files[SOURCE.as_posix()]), sum(len(m['names']) for m in manifest.values()), 'cases discovered')
    return 0


def main(argv=None):
    args = parser().parse_args(argv)
    run = None
    report = {'mode': args.mode, 'cases': []}
    try:
        if args.mode == 'verify':
            return verify()
        require_windows()
        if args.nt_bin is None:
            raise ValueError('--nt-bin is required for compilation/runtime modes')
        run = new_run(args.artifacts_root, args.mode)
        source_bytes = (ROOT / SOURCE).read_bytes()
        report['source_sha256'] = digest(source_bytes)
        snapshot = run / 'production.cs'
        snapshot.write_bytes(source_bytes)
        tools = build_tools(args.nt_bin, run)
        if args.mode in ('compile', 'ui', 'tour'):
            report['reference_sha256'] = {p.name: digest(p.read_bytes()) for p in wpf_references(tools)}
        if args.mode in ('ui', 'tour'):
            run_ui(tools, snapshot, report, args)
        elif args.mode == 'compile':
            output = compile_artifact(tools, run, [snapshot], 'full', wpf_references(tools))
            report['compile_only'] = True
            report['artifact_sha256'] = digest(output.read_bytes())
            report['references'] = metadata(output.read_bytes())['references']
            diagnostics = (run / 'compiler-diagnostics.txt').read_text(encoding='utf-8')
            codes = re.findall(r'\b(?:warning|error) (CS\d+):', diagnostics)
            report['diagnostic_counts'] = {code: codes.count(code) for code in sorted(set(codes))}
            report['exit_code'] = 0
        else:
            text = source_bytes.decode('utf-8-sig').replace('\r\n', '\n')
            body = extract(text, 'pure' if args.mode == 'pure' else 'engine')
            header = 'using System;using System.Collections.Generic;using System.Globalization;using System.IO;using System.Linq;using System.Threading;using System.Xml.Linq;'
            if args.mode != 'pure':
                header += 'using NinjaTrader.Cbi;'
            extracted = run / 'extracted.cs'
            extracted.write_text(header + '\nnamespace NinjaTrader.NinjaScript.AddOns.Kinfx {\n' + body + '\n}', encoding='utf-8')
            report['extracted_sha256'] = digest(extracted.read_bytes())
            fixtures = FIXTURES[args.mode]
            inputs = {'tests/' + f: (ROOT / 'tests' / f).read_bytes() for f in sum(FIXTURES.values(), [])
                      if (ROOT / 'tests' / f).is_file()}
            manifest = fixture_manifest(inputs)
            report['manifest'] = {f: manifest[f] for f in fixtures}
            report['input_hashes'] = {'extracted.cs': report['extracted_sha256']}
            for fixture in fixtures:
                raw = inputs['tests/' + fixture]
                names = manifest[fixture]['names']
                class_name = re.findall(r'\bclass\s+(RiskTests|EngineTests|EngineSafetyTests)\s*\{', raw.decode('utf-8-sig'))[0]
                folder = run / Path(fixture).stem
                folder.mkdir()
                f = folder / fixture
                f.write_bytes(raw)
                runner = folder / 'runner.cs'
                runner.write_text(runner_source(class_name, names), encoding='utf-8')
                for p in (f, runner):
                    report['input_hashes'][p.relative_to(run).as_posix()] = digest(p.read_bytes())
                exe = compile_artifact(tools, folder, [extracted, f, runner], 'plain')
                expected_hash = digest(exe.read_bytes())
                for name in names:
                    if digest(exe.read_bytes()) != expected_hash:
                        raise ManifestError('artifact changed after compilation')
                    case_folder = case_directory(folder, len(report['cases']))
                    case_folder.mkdir()
                    result = execute_case(tools, case_folder, exe, name)
                    result['fixture'] = fixture
                    result['log_directory'] = case_folder.relative_to(run).as_posix()
                    result['command'] = ['<audited-framework-artifact>', name]
                    report['cases'].append(result)
                    print(result['status'], fixture, name)
                    if result['status'] == 'MISMATCH' or result['artifact_sha256'] != expected_hash or digest(exe.read_bytes()) != expected_hash:
                        raise ManifestError('compiled manifest or artifact mismatch')
                    if result['status'].startswith('HARNESS'):
                        raise ValueError('case harness or runtime audit failed')
            report['pass'] = sum(r['status'] == 'PASS' for r in report['cases'])
            report['fail'] = sum(r['status'] == 'FAIL' for r in report['cases'])
            report['harness_errors'] = sum(r['status'].startswith('HARNESS') for r in report['cases'])
            report['exit_code'] = 1 if report['fail'] else 0
        report['source_changed_since_snapshot'] = digest((ROOT / SOURCE).read_bytes()) != report['source_sha256']
        check_snapshot(report, snapshot)
        if args.mode == 'compile':
            print('COMPILE_ONLY_OK')
    except ManifestError as ex:
        report['exit_code'] = 3
        report['incident'] = str(ex)
        print('MANIFEST_ERROR', str(ex))
    except Exception as ex:
        report['exit_code'] = 2
        report['incident'] = str(ex)
        print('HARNESS_ERROR', str(ex))
    finally:
        if run:
            try:
                (run / 'result.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
                print('RESULT', run / 'result.json')
            except OSError:
                report['exit_code'] = 2
                print('HARNESS_ERROR could not write result manifest')
    return report.get('exit_code', 2)


if __name__ == '__main__':
    sys.exit(main())
