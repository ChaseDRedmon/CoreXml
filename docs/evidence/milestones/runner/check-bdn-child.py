from pathlib import Path
import json,sys,re,hashlib
n,entry,sha,log,folder=sys.argv[1:]
child=Path(folder).resolve()
log=Path(log).read_text().splitlines()
cores=[r.lower() for line in log for r in re.findall(r'coreSha256=([a-fA-F0-9]+)',line)]
pfs=[line for line in log if line.startswith('BDN-') and 'PREFLIGHT' in line]
launches=[line for line in log if line.startswith('// Execute: dotnet ')]
exits=[line for line in log if re.fullmatch('// Benchmark Process [0-9]+ has exited with code 0[.]',line)]
runtimes=[line for line in log if line.startswith('// Runtime=')]
expected={'10':'10.0.8','11':'11.0.1'}[n]
assert all(line.startswith('// Runtime=.NET '+expected+' ') for line in runtimes)
assert set(cores)=={sha} and len(cores)==len(pfs)==len(launches)==len(exits)==len(runtimes)>0,(set(cores),len(cores),len(pfs),len(launches),len(exits),len(runtimes))
assert all('dotnet '+entry+'.dll ' in l and l.endswith(' in '+str(child)) for l in launches),launches[0]
assert sha==hashlib.sha256((child/'System.Text.Xml.dll').read_bytes()).hexdigest()
assert json.loads((child/(entry+'.runtimeconfig.json')).read_bytes())['runtimeOptions']['tfm']=='net'+n+'.0'
print(len(pfs),entry,sha,expected)
