"""Verify the exact DeepSeek source-built delivery, native UI and private-data exclusions."""
import argparse
from datetime import datetime, timezone
import hashlib
import io
import json
from pathlib import Path
from zipfile import ZipFile


def sha(value):
    return hashlib.sha256(value).hexdigest()


def main():
    project=Path(__file__).resolve().parents[3]
    parser=argparse.ArgumentParser()
    parser.add_argument('--package',type=Path,default=project / 'platforms/arcmap/out/GISAgent-ArcMap-0.11.0-Windows-x64.zip')
    parser.add_argument('--report',type=Path,required=True)
    args=parser.parse_args()
    with ZipFile(args.package) as outer:
        assert outer.testzip() is None
        prefix=args.package.stem+'/'
        manifest=json.loads(outer.read(prefix+'manifest.json'))
        assert manifest['agentEngine']=='monster-hero-agent' and manifest['nativeUiPreserved'] is True
        assert manifest['agentRevision']=='841f76d3c51966375ebed9b25512ebce4ac02079'
        for line in outer.read(prefix+'SHA256SUMS.txt').decode().splitlines():
            digest,name=line.split('  ',1)
            assert sha(outer.read(prefix+name))==digest,name
        with ZipFile(io.BytesIO(outer.read(prefix+'GISAgent-Runtime-win-x64.zip'))) as runtime, ZipFile(io.BytesIO(outer.read(prefix+'GISAgent-Agent-Kernel-Source.zip'))) as source, ZipFile(io.BytesIO(outer.read(prefix+'GISAgent-ArcMap.esriAddIn'))) as addin, ZipFile(io.BytesIO(outer.read(prefix+'GISAgent-ArcMap-Source.zip'))) as native:
            for archive in (runtime,source,addin,native):
                assert len(archive.namelist())==len(set(archive.namelist())), 'Duplicate ZIP entries'
                assert archive.testzip() is None
            metadata=json.loads(runtime.read('runtime/monster-build.json'))
            assert sha(runtime.read('runtime/monster-build.json'))==manifest['buildMetadataSha256']
            assert metadata['engine']=='monster-hero-agent' and metadata['upstreamKernel']=='deepseek-harness' and metadata['revision']==manifest['agentRevision']
            for name,digest in metadata['builtFiles'].items():
                assert sha(runtime.read('runtime/'+name))==digest,name
            assert 'runtime/vendor/agent-kernel/packages/core/agent-loop/src/index.ts' in source.namelist()
            assert 'runtime/vendor/agent-kernel/LICENSE' in source.namelist()
            for name in runtime.namelist():
                assert '/vendor/pi/' not in name and '/llm-pi-ai/' not in name and '/@earendil-works/' not in name, name
                if name.endswith('/package.json'):
                    value=json.loads(runtime.read(name))
                    assert not value.get('name','').startswith('@earendil-works/pi-'), name
                    for kind in ('dependencies','optionalDependencies','peerDependencies'):
                        assert not any(key.startswith('@earendil-works/pi-') or key=='@deepseek-ai/dsh-llm-pi-ai' for key in value.get(kind,{})), name
            for archive in (runtime,source,native):
                for name in archive.namelist():
                    assert Path(name).name not in {'arcmap-model.json','arcmap-models.json','preferences.json','trusted-projects.json','work-projects.json','weather-cache.json'},name
            for name in ('index.mjs','agent-entry.mjs','terminal-gis.mjs','cli-bootstrap.mjs','monster-hero/plugin.mjs','monster-hero/provider.mjs','monster-hero/kernel.mjs','monster-hero/native-protocols.mjs','monster-hero/model-capabilities.mjs','host-tools/permissions.mjs'):
                expected=(project / 'runtime' / name).read_bytes()
                assert runtime.read('runtime/'+name)==source.read('runtime/'+name)==expected,name
            config=addin.read('Config.xml').decode('utf-8-sig')
            assert '<Version>'+manifest['version']+'</Version>' in config
            assert 'Monster Hero GIS Agent' in config and 'GisAgent_ArcMap_Workspace' in config
            binary=project / 'platforms/arcmap/bin/Release/net48'
            for name in ('GisAgent.ArcMap.dll','Newtonsoft.Json.dll','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll'):
                assert addin.read('Install/'+name)==(binary/name).read_bytes(),name
            for name in ('AgentPanel.cs','ConversationView.cs','WorkspacePanel.cs','ArcMapTools.NativeGp.cs'):
                assert native.read('platforms/arcmap/'+name)==(project/'platforms/arcmap'/name).read_bytes(),name
            dll=sha(addin.read('Install/GisAgent.ArcMap.dll'))
            report={'checkedAt':datetime.now(timezone.utc).isoformat(),'version':manifest['version'],'engine':manifest['agentEngine'],'revision':manifest['agentRevision'],'packageSha256':sha(args.package.read_bytes()),'nativeDllSha256':dll,'builtFilesVerified':len(metadata['builtFiles']),'sourceIncluded':True,'oldKernelAbsent':True,'privateConfigurationExcluded':True,'passed':True}
    args.report.parent.mkdir(parents=True,exist_ok=True)
    args.report.write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    print(json.dumps(report))


if __name__=='__main__':
    main()
