"""Build #659 runner variants next to the original scripts in the reproduction directory."""
from hashlib import sha256
from pathlib import Path

EXPECTED = {
    'await-job.sh': '17c6d14bd77f866d36a06463b33c17fefb6c8f5d7e1fc14559a06d2826d8363b',
    'await-archive.sh': 'a39518b6fcfd7a61a76bc70640ad3e0efb14e48e6c1d1d13f811255d3ad8bedc',
    'await-capture.py': '06f1f3d618d13dfe819eafb08070c4d354c40e0b10a5608df1af47c45bd22d31',
}


def adapt(source, target, replacements):
    text = Path(source).read_text()
    for before, after in replacements:
        if text.count(before) != 1:
            raise ValueError(source)
        text = text.replace(before, after)
    if sha256(text.encode()).hexdigest() != EXPECTED[target]:
        raise ValueError(target)
    with (Path('helpers') / target).open('xb') as f:
        f.write(text.encode())


# Retain the .NET 10 fixed-iteration child, which has a different name from DefaultJob.
adapt('helpers/selected-job.sh', 'await-job.sh', [
    ('test ! -e "$bin/System.Text.Xml.Benchmarks-DefaultJob-1"', 'test "$(find "$bin" -maxdepth 1 -name \'System.Text.Xml.Benchmarks-Job-*\'|wc -l)" = 0'),
    ('    test "$n" = 11\n    filters=(\'P4', '    filters=(\'P4'),
    ('helpers/archive-selected.sh', 'helpers/await-archive.sh')])
adapt('helpers/archive-selected.sh', 'await-archive.sh', [
    (' test "$scope" = default || test "$scope" = flat || test "$scope" = borrowed\n entry=System.Text.Xml.Benchmarks-DefaultJob-1\n generated="$bin/$entry"', ''' test "$scope" = async
 files=("$bin"/System.Text.Xml.Benchmarks-Job-*)
 test "${#files[@]}" = 1
 generated=${files[0]}
 entry=$(basename "$generated")
 test -d "$generated"''')])
adapt('analysis/micro/capture.py', 'await-capture.py', [
    ("STAGES = ('prior', 'pre', 'post', 'combined')", "STAGES = ('bool', 'enum')"),
    ("assert stage == 'combined' and runtime == '11' and 1 <= trial <= 6", "assert mode == ('off' if runtime == '10' else 'both') and trial in (1, 2)")])
