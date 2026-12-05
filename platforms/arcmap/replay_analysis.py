"""Inspect a verified processing export; execute only with --run and a new output."""
from __future__ import print_function
import argparse
import hashlib
import io
import json
import os
import subprocess
import sys
import tempfile


def load_json(path):
    with io.open(path, 'r', encoding='utf-8-sig') as stream:
        return json.load(stream)


def digest(path):
    value = hashlib.sha256()
    with open(path, 'rb') as stream:
        for block in iter(lambda: stream.read(1024*1024), b''):
            value.update(block)
    return value.hexdigest()


def replay(manifest_path, output=None, execute=False, python=None):
    manifest = load_json(manifest_path)
    if digest(manifest['recordFile']) != manifest['recordFileSha256']:
        raise ValueError('The processing record changed after its verified export.')
    if digest(manifest['workerScript']) != manifest['workerScriptSha256']:
        raise ValueError('The worker implementation differs from the recorded version. Use the matching release.')
    record = load_json(manifest['recordFile'])
    request = record['request']
    if request.get('tool') == 'gis_add_to_map':
        raise ValueError('Map changes must be replayed through a live GIS Agent host.')
    if record.get('result', {}).get('inputChangeExpected'):
        raise ValueError('In-place data edits require a fresh copy and review in the GIS host; no automatic replay.')
    if '[redacted' in json.dumps(request):
        raise ValueError('This operation contains omitted credentials; prepare an authenticated input in the GIS host.')
    for item in record.get('inputs', []):
        if item.get('sha256') and digest(item['source']) != item['sha256']:
            raise ValueError('An input differs from the recorded content: ' + item['source'])
    datasets = [item['value'] for item in record.get('result', {}).get('outputs', []) if item.get('dataset')]
    if output:
        if len(datasets) != 1 or not os.path.isabs(output):
            raise ValueError('Output replacement requires one dataset output and an absolute new path.')
        old = datasets[0]
        def replace(value):
            if isinstance(value, dict):
                return {key: replace(item) for key, item in value.items()}
            if isinstance(value, list):
                return [replace(item) for item in value]
            return output if value == old else value
        request = replace(request)
        datasets = [output]
    if not datasets:
        raise ValueError('No reproducible dataset output was recorded.')
    if any(os.path.exists(path) for path in datasets):
        raise ValueError('An output exists. Choose --output with a new location; existing data is never overwritten.')
    request['overwrite'] = False
    result = dict(tool=request['tool'], outputs=datasets, executed=False,
                  conditions='Original software, license, input datasets, environments and recorded selections are required; map addition is separate.')
    if not execute:
        return result
    executable = python or manifest['python']
    with tempfile.TemporaryDirectory(prefix='gis-agent-replay-') as folder:
        input_path, result_path = os.path.join(folder, 'request.json'), os.path.join(folder, 'result.json')
        with io.open(input_path, 'w', encoding='utf-8') as target:
            target.write(json.dumps(request, ensure_ascii=False))
        subprocess.check_call([executable, manifest['workerScript'], input_path, result_path])
        observed = load_json(result_path)
        if observed.get('error'):
            raise RuntimeError(observed['error'])
        result.update(executed=True, result=observed, validationRequired=True)
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('manifest')
    parser.add_argument('--output')
    parser.add_argument('--python')
    parser.add_argument('--run', action='store_true')
    args = parser.parse_args()
    try:
        print(json.dumps(replay(args.manifest, args.output, args.run, args.python), ensure_ascii=True))
    except Exception as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
