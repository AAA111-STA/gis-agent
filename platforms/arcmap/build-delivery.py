"""Package the native ArcMap UI and locally source-built agent kernel closure."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import copy
from zipfile import ZipFile, ZIP_DEFLATED, ZIP_STORED

VERSION = '0.11.1'
REVISION = '841f76d3c51966375ebed9b25512ebce4ac02079'


def version_key(value):
    """把 10.8 这类版本号转成可比较的整数元组。"""
    return tuple(int(part) for part in value.split('.'))


def arc_addin_builds(platform):
    """收集 out/versions/<ver>/GisAgent.ArcMap.esriAddIn，按版本从新到旧返回。"""
    root = platform / 'out' / 'versions'
    builds = {}
    if root.is_dir():
        for directory in root.iterdir():
            addin = directory / 'GisAgent.ArcMap.esriAddIn'
            if directory.is_dir() and re.fullmatch(r'10\.[3-8]', directory.name) and addin.is_file():
                builds[directory.name] = addin
    if not builds:
        raise RuntimeError('out/versions/<version>/GisAgent.ArcMap.esriAddIn 不存在，请先按 Desktop 版本运行 build.ps1。')
    return dict(sorted(builds.items(), key=lambda item: version_key(item[0]), reverse=True))


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def regular_files(root, exclude=()):
    """Never follow workspace junctions, including pnpm's unused hoisted aliases."""
    for directory, directories, files in os.walk(root, followlinks=False):
        directories[:] = sorted(name for name in directories if name not in exclude
                                and not os.path.islink(Path(directory) / name)
                                and not os.path.isjunction(Path(directory) / name))
        for name in sorted(files):
            path = Path(directory) / name
            if not path.is_symlink():
                yield path


def write_zip(path, pairs):
    with ZipFile(path, 'w', ZIP_DEFLATED) as archive:
        for source, name in pairs:
            archive.write(source, name)


def stage_file(source, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    if destination.exists():
        if source.stat().st_size == destination.stat().st_size and source.stat().st_mtime_ns == destination.stat().st_mtime_ns:
            return
        destination.unlink()
    try:
        os.link(source, destination)
    except OSError:
        shutil.copy2(source, destination)


def main():
    platform = Path(__file__).resolve().parent
    project = platform.parents[1]
    runtime = project / 'runtime'
    source = runtime / 'vendor/agent-kernel'
    builds = arc_addin_builds(platform)
    parser = argparse.ArgumentParser()
    parser.add_argument('--deployment', type=Path, required=True,
                        help='pnpm deploy --prod --legacy --config.node-linker=hoisted output')
    parser.add_argument('--stage', type=Path, required=True, help='new empty candidate runtime directory')
    parser.add_argument('--reuse-stage', action='store_true', help='resume this project-owned packaging stage')
    parser.add_argument('--reuse-libraries', action='store_true', help='reuse an already smoke-tested immutable local Harness closure')
    parser.add_argument('--reuse-runtime-archive', action='store_true', help='refresh only product files in a complete immutable dependency archive')
    args = parser.parse_args()
    if not args.reuse_stage and args.stage.exists() and any(args.stage.iterdir()):
        raise RuntimeError('Use a new empty staging directory; previous evidence is not overwritten.')
    stage = args.stage
    stage.mkdir(parents=True, exist_ok=True)
    for name in ('index.mjs', 'agent-entry.mjs', 'terminal-gis.mjs', 'cli-bootstrap.mjs',
                 'package.json', 'package-lock.json', 'README.md', 'kernel-migration.json', '内核组成与源码复用.md'):
        destination=stage / name
        if destination.exists():
            destination.unlink()
        shutil.copy2(runtime / name, destination)
    shutil.copy2(platform / 'THIRD_PARTY_NOTICES.md', stage / 'THIRD_PARTY_NOTICES.md')
    for folder in ('monster-hero', 'host-tools', 'bundled-skills'):
        for path in regular_files(runtime / folder):
            destination = stage / path.relative_to(runtime)
            if destination.exists():
                destination.unlink()
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, destination)
    cli = stage / 'vendor/agent-kernel/apps/cli'
    if not args.reuse_libraries:
        for path in regular_files(args.deployment, ('.git', '.cache')):
            destination = cli / path.relative_to(args.deployment)
            stage_file(path, destination)
    # pnpm's hoisted workspace aliases point back at the local source checkout.
    # Materialize their built files as ordinary directories; ship no junctions.
    aliases=[]
    for directory, directories, _files in ([] if args.reuse_libraries else os.walk(args.deployment, followlinks=False)):
        for name in list(directories):
            path=Path(directory) / name
            if path.is_symlink() or os.path.isjunction(path):
                directories.remove(name)
                target=path.resolve()
                if not (target.is_relative_to(source) or target.is_relative_to(args.deployment)):
                    raise RuntimeError('Deployment alias outside reviewed closure: '+str(path))
                aliases.append((path, target))
    for alias, target in aliases:
        for path in regular_files(target, ('node_modules', '.git', '__pycache__', '.cache')):
            stage_file(path, cli / alias.relative_to(args.deployment) / path.relative_to(target))
    if not (cli / 'lib/bin.js').is_file():
        raise RuntimeError('Agent kernel closure is missing its source-built CLI.')
    print('Agent kernel closure staged', flush=True)
    for name in ('LICENSE', 'MONSTER_HERO_SOURCE.json'):
        target = stage / 'vendor/agent-kernel' / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source / name, target)
    # A map of all delivered source-built JS makes the selected execution closure reviewable.
    tracked=subprocess.check_output(['git','-C',str(source),'ls-files','-z']).decode('utf-8').split('\0')
    packages={}
    for name in tracked:
        path=source / name
        if name.endswith('package.json') and path.is_file():
            value=json.loads(path.read_text(encoding='utf-8'))
            if value.get('name'):
                packages[value['name']]=path.parent
    built={}
    for path in regular_files(cli):
        if path.suffix!='.js' or '/lib/' not in path.as_posix():
            continue
        owner=path.parent
        while owner!=cli.parent and not (owner / 'package.json').is_file():
            owner=owner.parent
        if owner==cli.parent:
            continue
        package_name=json.loads((owner / 'package.json').read_text(encoding='utf-8')).get('name','')
        if not package_name.startswith('@deepseek-ai/'):
            continue
        expected=packages.get(package_name)
        if expected is None:
            if package_name.startswith('@deepseek-ai/dsh-') or package_name in ('@deepseek-ai/dsh','@deepseek-ai/cordis'):
                raise RuntimeError('No local source for delivered Harness package: '+package_name)
            # e.g. libreoffice-kit is a pinned third-party native library, not the Agent kernel.
            continue
        original=expected / path.relative_to(owner)
        if not original.is_file() or digest(path)!=digest(original):
            raise RuntimeError('Delivered JS differs from local source build: '+str(path))
        built[path.relative_to(stage).as_posix()]=digest(path)
    metadata = {'engine': 'monster-hero-agent', 'upstreamKernel': 'deepseek-harness', 'revision': REVISION, 'version': VERSION,
                'entry': 'index.mjs', 'launcher': 'vendor/agent-kernel/apps/cli/lib/bin.js',
                'ui': 'existing native ArcMap UI', 'builtFiles': built}
    (stage / 'monster-build.json').write_text(json.dumps(metadata, indent=2) + '\n', encoding='utf-8')
    print('Build metadata recorded: '+str(len(built))+' JS files', flush=True)
    ownership = {'product': 'GIS Agent', 'component': 'runtime', 'version': VERSION}
    (stage / 'gis-agent-runtime-install.json').write_text(json.dumps(ownership) + '\n', encoding='utf-8')
    delivery = platform / 'out' / ('GISAgent-ArcMap-' + VERSION + '-Windows-x64')
    delivery.mkdir(exist_ok=True)
    # 旧版本可能留下已改名的交付物，发布目录只保留当前品牌文件。
    for legacy in ('GISAgent-DeepSeek-Source.zip', 'DeepSeek内核迁移与验收.md'):
        stale = delivery / legacy
        if stale.exists():
            stale.unlink()
    node = runtime / 'toolchain/node-v24.22.3-win-x64'
    runtime_archive=delivery / 'GISAgent-Runtime-win-x64.zip'
    if args.reuse_runtime_archive:
        replacements={'runtime/'+path.relative_to(stage).as_posix():path for path in regular_files(stage, ('vendor',))}
        node_ownership=stage.parent / 'node-install-ownership.json'
        node_ownership.write_text(json.dumps({**ownership, 'component': 'node'})+'\n',encoding='utf-8')
        replacements['node/gis-agent-runtime-install.json']=node_ownership
        temporary=runtime_archive.with_suffix('.updating.zip')
        with ZipFile(runtime_archive) as previous, ZipFile(temporary, 'w', ZIP_DEFLATED) as archive:
            for info in previous.infolist():
                if info.filename in replacements:
                    continue
                with previous.open(info) as input_stream, archive.open(copy.copy(info), 'w') as output_stream:
                    shutil.copyfileobj(input_stream, output_stream)
            for name,path in replacements.items():
                archive.write(path,name)
        temporary.replace(runtime_archive)
    else:
        with ZipFile(runtime_archive, 'w', ZIP_DEFLATED) as archive:
            for path in regular_files(stage):
                archive.write(path, 'runtime/' + path.relative_to(stage).as_posix())
            for path in regular_files(node):
                archive.write(path, 'node/' + path.relative_to(node).as_posix())
            archive.writestr('node/gis-agent-runtime-install.json', json.dumps({**ownership, 'component': 'node'}))
    print('Runtime archive written', flush=True)
    with ZipFile(delivery / 'GISAgent-Agent-Kernel-Source.zip', 'w', ZIP_DEFLATED) as archive:
        for path in regular_files(runtime, ('node_modules', '.git', 'lib', 'dist', 'toolchain', '__pycache__', 'vendor', '.turbo', '.cache', '.venv')):
            if path.suffix not in ('.pyc', '.tsbuildinfo', '.zip', '.tgz', '.gz'):
                archive.write(path, path.relative_to(project).as_posix())
        for name in sorted(set(tracked+['MONSTER_HERO_SOURCE.json'])):
            path=source / name
            if name and path.is_file() and not path.is_symlink():
                archive.write(path,path.relative_to(project).as_posix())
        for name in ('tests/runtime-contract.test.mjs','docs/集成约定.md','docs/内核迁移工作记录.md'):
            archive.write(project / name,name)
    print('Source archive written', flush=True)
    # 每个 Desktop 版本保留独立构建；根目录副本沿用最高版本，兼容既有单文件安装包与校验脚本。
    addins_root = delivery / 'addins'
    if addins_root.exists():
        shutil.rmtree(addins_root)
    addin_paths = {}
    for version, addin in builds.items():
        target = addins_root / version / 'GISAgent-ArcMap.esriAddIn'
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(addin, target)
        addin_paths[version] = target.relative_to(delivery).as_posix()
    shutil.copy2(builds[next(iter(builds))], delivery / 'GISAgent-ArcMap.esriAddIn')
    (delivery / 'addins.json').write_text(
        json.dumps({'addins': addin_paths}, indent=2) + '\n', encoding='utf-8')
    shutil.copy2(platform / 'out/GisAgent.Raster.win-x64.zip', delivery / 'GisAgent.Raster.win-x64.zip')
    documents = ('安装说明.md', '终端工作区与会话管理.md', '任务过程与动态结果.md', 'GIS任务理解与澄清.md', '内核迁移与验收.md', '科研图表工作台.md')
    for name in ('Install-ArcMap.ps1', 'Install-ArcMap.cmd', 'Install-Directory.ps1', 'ArcMap-Version.ps1', 'Uninstall-ArcMap.ps1', 'Uninstall-ArcMap.cmd', 'Open-GISAgentLink.ps1', *documents):
        shutil.copy2(platform / name, delivery / name)
    setup = (project / 'installer/Runtime-Setup.ps1').read_text(encoding='utf-8-sig')
    # Use the platform's checked directory mover across redirected profile volumes.
    replacements = {
        'Move-Item -LiteralPath $target -Destination (Join-Path $backup $component)': 'Move-InstallDirectory $target (Join-Path $backup $component)',
        'Move-Item -LiteralPath (Join-Path $stage $component) -Destination (Join-Path $root $component)': 'Move-InstallDirectory (Join-Path $stage $component) (Join-Path $root $component)',
        'Move-Item -LiteralPath (Join-Path $root $component) -Destination (Join-Path $stage $component)': 'Move-InstallDirectory (Join-Path $root $component) (Join-Path $stage $component)',
        'Move-Item -LiteralPath (Join-Path $backup $component) -Destination (Join-Path $root $component)': 'Move-InstallDirectory (Join-Path $backup $component) (Join-Path $root $component)',
    }
    for before, after in replacements.items():
        setup = setup.replace(before, after)
    setup = setup.replace("$ErrorActionPreference = 'Stop'", "$ErrorActionPreference = 'Stop'\n. (Join-Path $PSScriptRoot 'Install-Directory.ps1')")
    (delivery / 'Runtime-Setup.ps1').write_text(setup, encoding='utf-8-sig')
    shutil.copy2(platform / 'vendor/webview2/MicrosoftEdgeWebview2Setup.exe', delivery / 'MicrosoftEdgeWebview2Setup.exe')
    write_zip(delivery / 'GISAgent-ArcMap-Source.zip', ((path, path.relative_to(project).as_posix()) for path in regular_files(platform, ('out', 'bin', 'obj', '__pycache__')) if path.suffix != '.pyc'))
    manifest = {'product': 'Monster Hero GIS Agent for ArcMap', 'version': VERSION,
                'host': 'ArcMap ' + '/'.join(builds), 'addins': addin_paths,
                'agentEngine': 'monster-hero-agent', 'agentRevision': REVISION,
                'upstreamKernel': 'deepseek-harness', 'node': '24.22.3',
                'rasterEngine': 'Rasterio 1.5.0 / GDAL 3.12.1', 'entry': 'Install-ArcMap.cmd',
                'buildMetadataSha256': digest(stage / 'monster-build.json'), 'nativeUiPreserved': True}
    (delivery / 'manifest.json').write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
    (delivery / 'SHA256SUMS.txt').write_text(''.join(
        digest(path) + '  ' + path.relative_to(delivery).as_posix() + '\n'
        for path in sorted(delivery.rglob('*'))
        if path.is_file() and path.name != 'SHA256SUMS.txt'), encoding='utf-8')
    combined = delivery.parent / (delivery.name + '.zip')
    with ZipFile(combined, 'w', ZIP_STORED) as archive:
        for path in sorted(delivery.rglob('*')):
            if path.is_file():
                archive.write(path, delivery.name + '/' + path.relative_to(delivery).as_posix())
    Path(str(combined) + '.sha256').write_text(digest(combined) + '  ' + combined.name + '\n', encoding='utf-8')
    print(json.dumps({'delivery': str(delivery), 'package': str(combined), 'stage': str(stage),
                      'builtFiles': len(built), 'addins': list(builds)}))


if __name__ == '__main__':
    main()
