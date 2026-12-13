"""Measure allocations and approximate live bytes for the same FHIR input as the MVC POST."""
import argparse
import csv
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
from statistics import median
import subprocess

HERE = Path(__file__).resolve().parent
HOSTS = {'10': '10.0.8', '11': '11.0.1'}
MODULES = ['System.Text.Xml', 'System.Text.Xml.AspNetCore', 'System.Text.Xml.Healthcare.Contracts']
COLUMNS = 'runtime trial entries mode length sha256 reads thread_bytes process_bytes initial live cleared'.split()
MODES = ['pipe', 'generated', 'reflection']
SIZES = {50: 80, 500: 8, 5000: 1}


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def files(folder):
    return {k:digest(folder / (k + '.dll')) for k in MODULES}


def schedule():
    for trial in range(1, 4):
        for n in (['11', '10'] if trial != 2 else ['10', '11']):
            for entries in (SIZES if trial != 2 else reversed(SIZES)):
                for i in range(3):
                    yield n, trial, entries, MODES[(i + trial - 1) % 3]


def collect(target, ten, eleven):
    out = target.resolve()
    out.mkdir()
    hosts, builds, hashes = {'10':ten.resolve(), '11':eleven.resolve()}, {}, {}
    for n, host in hosts.items():
        work = out / n
        shutil.copytree(HERE / 'Probe', work)
        tfm = 'net' + n + '.0'
        with (out / f'build-{n}.log').open('xb') as log:
            subprocess.run(['dotnet', 'build', 'Probe.csproj', '-c', 'Release', '-p:ProbeTarget=' + tfm,
                            '-p:HostFolder=' + str(host)], cwd=work, stdout=log, stderr=subprocess.STDOUT,
                           timeout=180, check=True)
        builds[n] = work / 'bin/Release' / tfm
        assert files(builds[n]) == files(host)
        hashes[n] = dict(dependencies=files(host), probe=digest(builds[n] / 'Probe.dll'))
    with (out / 'modules.json').open('x') as f:
        json.dump(hashes, f, indent=2)
        f.write('\n')
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT='1', DOTNET_gcServer='0', DOTNET_TieredCompilation='0')
    for n, trial, entries, mode in schedule():
        assert files(builds[n]) == hashes[n]['dependencies']
        assert digest(builds[n] / 'Probe.dll') == hashes[n]['probe']
        args = ['taskset', '-c', '2', 'dotnet', 'Probe.dll', str(entries), str(trial), mode,
                *[hashes[n]['dependencies'][key] for key in MODULES]]
        with (out / f'{n}-{trial}-{entries}-{mode}.csv').open('xb') as f:
            subprocess.run(args, cwd=builds[n], stdout=f, env=env, check=True, timeout=180)
        print(n, trial, entries, mode, flush=True)


def table(path, rows, new):
    output = io.StringIO()
    writer = csv.DictWriter(output, list(rows[0]), lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)
    data = output.getvalue().encode()
    if new:
        with path.open('xb') as f:
            f.write(data)
    assert path.read_bytes() == data


def read(path):
    with path.open(newline='') as f:
        return list(csv.DictReader(f))


def summarize(trials, http):
    identity = json.loads((HERE / 'modules.json').read_text())
    receipt = json.loads((http / 'receipts.json').read_text())
    assert receipt['product'] == '2d8eb59cc187990a8738171961dec2440981c214'
    assert set(identity) == set(HOSTS)
    for n in HOSTS:
        modules = receipt['hosts']['current' + n]['assemblies']
        assert identity[n]['dependencies'] == {k:modules[k] for k in MODULES}
        assert len(bytes.fromhex(identity[n]['probe'])) == 32
    benchmarks = {(r['runtime'][5:], r['workload'], r['mode']): r for r in read(http / 'medians.csv')
                  if r['stage'].startswith('current') and r['suite'] == 'fhir-aspnetcore' and r['operation'] == 'POST'}
    wire = {}
    for row, (n, trial, entries, mode) in zip(trials, schedule(), strict=True):
        assert list(row) == COLUMNS
        assert (row['runtime'], int(row['trial']), int(row['entries']), row['mode']) == (HOSTS[n], trial, entries, mode)
        assert int(row['reads']) == SIZES[entries]
        assert int(row['process_bytes']) >= int(row['thread_bytes']) > 0
        assert int(row['live']) > max(int(row[k]) for k in ('initial', 'cleared'))
        assert len(bytes.fromhex(row['sha256'])) == 32
        assert wire.setdefault(entries, row['sha256']) == row['sha256']
        assert row['length'] == benchmarks[HOSTS[n], 'bundle-' + str(entries), 'stx-sourcegen']['request_bytes']
    assert len(trials) == 54
    for n, runtime in HOSTS.items():
        for entries, count in SIZES.items():
            for mode in MODES:
                data = [r for r in trials if (r['runtime'], r['entries'], r['mode']) == (runtime, str(entries), mode)]
                assert len(data) == 3
                row = dict(runtime=runtime, entries=entries, mode=mode, request_bytes=data[0]['length'])
                for col in ('thread_bytes', 'process_bytes', 'initial', 'cleared'):
                    if col.endswith('_bytes'):
                        values = [int(r[col]) / count for r in data]
                        label = col
                    else:
                        values = [(int(r['live']) - int(r[col])) / count for r in data]
                        label = 'live_minus_' + col
                    row[label] = round(median(values), 3)
                    row[label + '_min'] = round(min(values), 3)
                    row[label + '_max'] = round(max(values), 3)
                name = 'stx-sourcegen' if mode == 'generated' else 'stx-reflection'
                row['pipeline_B_req'] = (benchmarks[runtime, 'bundle-' + str(entries), name]['managed_b_per_req']
                                         if mode != 'pipe' else '')
                yield row


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--collect', type=Path, nargs=3, metavar=('DESTINATION', 'HOST10', 'HOST11'))
    parser.add_argument('--capture', type=Path)
    parser.add_argument('--http', type=Path, default=HERE.parent / 'await/http')
    args = parser.parse_args()
    if args.collect:
        collect(*args.collect)
    else:
        if args.capture:
            with (HERE / 'modules.json').open('xb') as f:
                f.write((args.capture / 'modules.json').read_bytes())
            observations = []
            for n, trial, entries, mode in schedule():
                with (args.capture / f'{n}-{trial}-{entries}-{mode}.csv').open(newline='') as f:
                    observation, = list(csv.DictReader(f, fieldnames=COLUMNS))
                    observations.append(observation)
            table(HERE / 'trials.csv', observations, True)
        summary = list(summarize(read(HERE / 'trials.csv'), args.http))
        assert len(summary) == 18
        table(HERE / 'summary.csv', summary, args.capture is not None)
        print('PASS 54 processes, 18 allocation and retention summaries')
