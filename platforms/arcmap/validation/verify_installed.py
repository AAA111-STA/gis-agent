"""Compare an installed ArcMap build and preserved settings with its exact package."""
import argparse
from datetime import datetime, timezone
import hashlib
import io
import json
import os
from pathlib import Path
from zipfile import ZipFile


def sha(content):
    return hashlib.sha256(content).hexdigest()


def read_bytes(path):
    # The host installer/.NET supports long paths even when this Python build
    # does not opt into the system-wide Windows long-path setting.
    absolute=os.path.abspath(path)
    if os.name=='nt' and not absolute.startswith('\\\\?\\'):
        absolute='\\\\?\\'+absolute
    return Path(absolute).read_bytes()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--package', required=True, type=Path)
    parser.add_argument('--root', required=True, type=Path)
    parser.add_argument('--addin', required=True, type=Path)
    parser.add_argument('--baseline', required=True, type=Path)
    parser.add_argument('--report', required=True, type=Path)
    args = parser.parse_args()
    root = args.root.resolve()
    cache = root.parent / 'AssemblyCache/{cc5e884f-c5b7-4dad-95fb-47c0eca9d83a}'
    baseline = json.loads(args.baseline.read_text(encoding='utf8'))
    settings_root = root / 'settings'
    settings = {path.relative_to(settings_root).as_posix(): sha(read_bytes(path))
                for path in sorted(settings_root.rglob('*')) if path.is_file()}
    assert settings == baseline['settings'], 'Settings files or contents changed during installation.'
    with ZipFile(args.package) as package:
        prefix = args.package.stem + '/'
        manifest = json.loads(package.read(prefix + 'manifest.json'))
        expected_addin = package.read(prefix + 'GISAgent-ArcMap.esriAddIn')
        assert args.addin.read_bytes() == expected_addin, 'Installed Add-In differs from the package.'
        with ZipFile(io.BytesIO(expected_addin)) as native, \
             ZipFile(io.BytesIO(package.read(prefix + 'GISAgent-Runtime-win-x64.zip'))) as runtime:
            runtime_count = 0
            for name in runtime.namelist():
                if not name.endswith('/') and name.split('/')[0] in ('node', 'runtime'):
                    assert sha(read_bytes(root / name)) == sha(runtime.read(name)), name
                    runtime_count += 1
            native_count = 0
            for name in native.namelist():
                if name.startswith('Install/') and not name.endswith('/'):
                    assert sha(read_bytes(cache / name.removeprefix('Install/'))) == sha(native.read(name)), name
                    native_count += 1
            core = json.loads((root / 'runtime/monster-build.json').read_text())
            assert core['engine'] == manifest['agentEngine'] == 'monster-hero-agent'
            assert core['revision'] == manifest['agentRevision']
            assert not (root / 'runtime/vendor/pi').exists()
            assert (root / 'Open-GISAgentLink.ps1').read_bytes() == package.read(prefix + 'Open-GISAgentLink.ps1')
    report = dict(checkedAt=datetime.now(timezone.utc).isoformat(), version=manifest['version'],
                  root=str(root), packageSha256=sha(args.package.read_bytes()),
                  addinSha256=sha(expected_addin), runtimeFilesMatched=runtime_count,
                  nativeCacheFilesMatched=native_count, settingsFilesPreserved=len(settings),
                  settingsExactlyPreserved=True, linkHandlerMatches=True,
                  agentRevision=core['revision'], oldKernelAbsent=True, passed=True)
    args.report.parent.mkdir(parents=True, exist_ok=True)
    args.report.write_text(json.dumps(report, indent=2), encoding='utf8')
    print(json.dumps(report))


if __name__ == '__main__':
    main()
