#!/usr/bin/env python3
"""Offline finite DRAFT 1 observations for P29/sa02; never invokes the CLI."""
import argparse
import base64
import io
import json
from pathlib import Path
import posixpath
import runpy
from urllib.parse import urljoin
import zipfile

# Reuse archive authentication, original catalog traversal and historical integrity checks.
corpus = runpy.run_path(str(Path(__file__).with_name('verify-canonical-corpus.py')))
require, read, identity = (corpus[k] for k in ('require', 'read', 'identity'))
P29 = 'ibm-valid-P29-ibm29v01.xml'
PINS = {
    P29: (627, '417a596e70993bc47a427a9104345b4ab2c4ee08ae4710a850a00b2e404f36a4',
          326, 'd0b12b8b1d1813f4fe901abad6c90e2e81050a6eae1681dc675e5236bd4ef4b9'),
    'sa02': (1310, 'c20fd51bcdf156016b201686e0857ca0cea3599cc3764f6a128ce6942d6cb98b',
             454, '41ce20200a223450f8b016aa71a424b4539d9bc0e97b26c7cc754817b592f8cb'),
}
SOURCE = 'xmlconf/sun/cxml.html'
SOURCE_PIN = {'Length': 5683, 'Sha256': 'a75352767f0b5725b8586dff2939f795cb221ffa199398b17693e56e5d7bb8fc'}


def difference(left, right):
    return next((i for i, (a, b) in enumerate(zip(left, right)) if a != b),
                None if len(left) == len(right) else min(len(left), len(right)))


def rule_expected(case, input_uri):
    # Finite source-authored projections, NOT a canonical parser or OUTPUT rewrites.
    # P29: internal forcat replacement, explicit empty end tags, significant source
    # LF/indentation escaped as Datachar, single notation, subset PI retained.
    if case == P29:
        return ("<!DOCTYPE animal [\n<!NOTATION animal_class SYSTEM 'ibm29v01.txt'>\n]>\n"
                '<?sound "This is a PI" ?>'
                '<animal>&#10;   <cat>This is a small cat</cat>&#10;   '
                '<tiger color="white">This is a white tiger in Mirage!!</tiger>&#10;   '
                '<cat></cat>&#10;   <leopard>&#10;      <small></small>&#10;      '
                '<big></big>&#10;   </leopard>&#10;</animal>').encode('utf-8')

    # sa02: all three declared notations in name order, even unused ones.
    # No dereference: compare segment-relative and root-relative URI spellings
    # for these two fixed local targets against the authentic catalog input URI.
    def shortest(target):
        path = input_uri.removeprefix('file://')
        require(input_uri.startswith('file:///') and len(input_uri) <= 4096 and
                all(s and s not in ('.', '..') and
                    all(c.isascii() and (c.isalnum() or c in '-._~') for c in s)
                    for s in path[1:].split('/')), 'unsupported sa02 input URI spelling')
        relative = posixpath.relpath(target, posixpath.dirname(path))
        value = min((relative, target), key=len)
        require(urljoin(input_uri, value) == 'file://' + target, 'URI arithmetic disagreement')
        return value

    null, tty = shortest('/dev/null'), shortest('/dev/tty')
    dtd = ("<!DOCTYPE attributes [\n<!NOTATION bar SYSTEM '" + tty + "'>\n"
           "<!NOTATION foo PUBLIC '-//public id//foo' '" + null + "'>\n"
           "<!NOTATION nonce SYSTEM '" + null + "'>\n]>\n")
    # XML attribute normalization: internal -> ' internal42 '; tokenized values
    # trim/collapse S after entity expansion; token defaults to a; CDATA unchanged.
    attributes = {
        'cdata': 'nothing happens to this one!', 'entities': 'unparsed-1 unparsed-2',
        'entity': 'unparsed-1', 'id': 'internal42', 'idref': 'internal42',
        'idrefs': 'internal42 internal42 internal42', 'nmtoken': 'this-gets-normalized',
        'nmtokens': 'this also gets normalized', 'notation': 'nonce', 'token': 'a',
    }
    return (dtd + '<attributes' + ''.join(' ' + k + '="' + attributes[k] + '"'
            for k in sorted(attributes)) + '></attributes>').encode('utf-8')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('archive', 'report', 'output'):
        parser.add_argument('--' + name, required=True, type=Path)
    parser.add_argument('--actual-bytes', type=Path,
                        help='separate CLI --actual-bytes report; absent means missing evidence')
    args = parser.parse_args()
    raw, report_bytes = read(args.archive), read(args.report)
    require(corpus['digest'](raw) == corpus['ARCHIVE'], 'archive pin mismatch')
    report = json.loads(report_bytes)
    require(report['Profile'] == corpus['PROFILE'], 'not the canonical-dtd profile')
    require(report['FileLimit'] == 4 * 1024 * 1024 and report['TotalLimit'] == corpus['LIMIT'],
            'canonical bounds drift')
    manifest = Path(report['Manifest'])
    require(manifest.is_absolute() and manifest.name == 'xmlconf.xml', 'invalid manifest path')
    results = report['Results']
    require(len(results) <= 2 and len({r['Id'] for r in results}) == len(results) and
            all(r['Id'] in PINS and r['Attribute'] == 'OUTPUT' for r in results),
            'report must select only original P29/sa02 OUTPUT')
    captures, capture_identity = {}, None
    if args.actual_bytes is not None:
        capture_bytes = read(args.actual_bytes)
        capture_identity = identity(capture_bytes)
        capture = json.loads(capture_bytes)
        require(capture['ComparisonReport'] == identity(report_bytes), 'capture/report identity mismatch')
        require([(r['Id'], r['Attribute']) for r in capture['Results']] ==
                [(r['Id'], r['Attribute']) for r in results], 'capture selections differ')
        captures = {r['Id']: r['OutputBase64'] for r in capture['Results']}
    rows = []
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        require(len(archive.infolist()) == 3697, 'archive layout drift')
        require(identity(archive.read(SOURCE)) == SOURCE_PIN, 'draft source pin mismatch')
        require(report['ManifestIdentity'] == identity(archive.read('xmlconf/xmlconf.xml')),
                'manifest archive identity mismatch')
        originals = {r['Id']: r for r in corpus['catalog'](archive) if r['Id'] in PINS}
        require(set(originals) == set(PINS), 'original case missing')
        for case, pins in PINS.items():
            original = originals[case]
            input_bytes = archive.read(original['InputMember'])
            golden = archive.read(original['ExpectedMember'])
            require(identity(input_bytes) == {'Length': pins[0], 'Sha256': pins[1]} and
                    identity(golden) == {'Length': pins[2], 'Sha256': pins[3]}, 'original byte pin drift')
            input_path = manifest.parent / original['InputMember'].removeprefix('xmlconf/')
            expected_path = manifest.parent / original['ExpectedMember'].removeprefix('xmlconf/')
            row = dict(Id=case, InputMember=original['InputMember'], ExpectedMember=original['ExpectedMember'],
                       Input=identity(input_bytes), OriginalOutput=identity(golden), InputUri=input_path.as_uri(),
                       HistoricalStatus='missing-evidence', RuleStatus='missing-evidence',
                       Detail='No comparison row or actual rendered bytes; historical hashes are not payloads.')
            matches = [r for r in results if r['Id'] == case]
            if matches:
                result = matches[0]
                require(result['Input'] == row['Input'] and result['Expected'] == row['OriginalOutput'] and
                        result['InputPath'] == str(input_path) and result['ExpectedPath'] == str(expected_path) and
                        result['Attributes'] == original['Attributes'], 'original input/OUTPUT metadata mismatch')
                require(result['Status'] in {'pass', 'mismatch', 'unsupported', 'resource-limit',
                        'parse-error', 'invalid-input', 'invalid-selection'}, 'unknown historical status')
                corpus['validate_comparison'](result)
                row.update(HistoricalStatus=result['Status'], HistoricalDetail=result['Detail'],
                           HistoricalFirstDifferingByte=result['FirstDifferingByte'], Actual=result['Actual'])
                payload = captures.get(case)
                if result['Status'] not in ('pass', 'mismatch'):
                    require(payload is None, 'failed render must not supply bytes')
                    row.update(RuleStatus='unsupported' if result['Status'] == 'unsupported' else 'not-evaluated',
                               Detail='Actual renderer did not return bytes: ' + result['Status'])
                elif payload is not None:
                    require(isinstance(payload, str) and len(payload) <= 4 * ((4 * 1024 * 1024 + 2) // 3),
                            'actual base64 exceeds renderer bound')
                    actual = base64.b64decode(payload, validate=True)
                    require(base64.b64encode(actual).decode('ascii') == payload and
                            len(actual) <= 4 * 1024 * 1024 and identity(actual) == result['Actual'],
                            'actual byte identity mismatch')
                    historical_difference = difference(actual, golden)
                    require(historical_difference == result['FirstDifferingByte'] and
                            result['Status'] == ('pass' if historical_difference is None else 'mismatch'),
                            'actual bytes contradict original OUTPUT comparison')
                    try:
                        expected = rule_expected(case, input_path.as_uri())
                    except RuntimeError as error:
                        row.update(RuleStatus='unsupported', Detail=str(error))
                    else:
                        offset = difference(actual, expected)
                        row.update(RuleStatus='match' if offset is None else 'mismatch',
                                   RuleExpected=identity(expected), RuleExpectedBase64=base64.b64encode(expected).decode('ascii'),
                                   RuleFirstDifferingByte=offset, Detail='Exact bytes against finite source-authored draft projection; not original OUTPUT acceptance.')
            rows.append(row)
    observation = dict(Scope='Bounded DRAFT 1 observations only; not W3C C14N, certification or #148/#4 closure.',
                       ArchiveSha256=corpus['ARCHIVE'], RuleSource=dict(Member=SOURCE, **SOURCE_PIN),
                       Rules=['CanonXML2 ::= DTD2? CanonXML; subset PI retained after synthesized DTD2 (P29).',
                              'All declared notations sorted, single-quoted identifiers; shortest relative URI (sa02).',
                              'CanonXML UTF-8, lexicographic attributes, explicit end tags, Datachar escaping; XML entity/default/attribute normalization.'],
                       ComparisonReport=identity(report_bytes), ActualBytesReport=capture_identity, Results=rows)
    with args.output.open('x', encoding='utf-8') as stream:
        json.dump(observation, stream, indent=2)
        stream.write('\n')
    return 0 if all(r['RuleStatus'] == 'match' for r in rows) else 1


if __name__ == '__main__':
    raise SystemExit(main())
