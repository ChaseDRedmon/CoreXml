#!/usr/bin/env python3
"""Bounded offline citation index; never a conformance verdict."""
import argparse
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import stat
import zipfile

# Fixed trusted sibling; report metadata never selects executable code.
_routing_spec = importlib.util.spec_from_file_location(
    'rule_reader_routing', Path(__file__).with_name('reader-routing.py'))
routing = importlib.util.module_from_spec(_routing_spec)
_routing_spec.loader.exec_module(routing)

LIMIT = 128 * 1024 * 1024
OUTPUT_LIMIT = 32 * 1024 * 1024
FINGERPRINT = '453325fe5af7eb5bc53498a75b1c7d77655cf22bccfd2455196f73ecbd7fdf77'
ARCHIVE = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
MANIFEST = 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52'
TARGETS = {'XML10-ed5': 'https://www.w3.org/TR/2008/REC-xml-20081126/',
           'NS10-ed3': 'https://www.w3.org/TR/2009/REC-xml-names-20091208/'}
HISTORICAL = dict(zip(map(str, range(84, 90)),
                      ('Letter', 'BaseChar', 'Ideographic', 'CombiningChar', 'Digit', 'Extender')))


def require(ok, message):
    if not ok:
        raise ValueError(message)


def processing_exception_type(identity, candidate, current=False):
    """Keep the legacy direct API; marked callers validate the actual route."""
    if current:
        routing.identity(identity, 'owned' if candidate else 'historical')
        return identity['OwnedExceptionType'] if candidate else 'System.Xml.XmlException'
    if 'OwnedExceptionType' not in identity:
        return 'System.Xml.XmlException'
    require(identity['OwnedExceptionType'] == 'System.Text.Xml.XmlProcessingException',
            'owned exception marker')
    require(identity['Engine'] == 'production', 'owned exception report engine')
    roles = ['XmlConformance', 'production-public-candidate-reader',
             'System.Xml-support-not-production-parser'] if candidate else [
             'XmlConformance', 'production-secure-wrapper', 'System.Xml-parser']
    require([c['Role'] for c in [identity['Tool'], *identity['Components']]] == roles,
            'owned exception report roles')
    return identity['OwnedExceptionType'] if candidate else 'System.Xml.XmlException'


def validate_processing_exception(evidence, xml_exception_type):
    """Raw byte-route categories only; no translation of native/owned failures."""
    allowed = ((xml_exception_type, 'System.NotSupportedException')
               if evidence['Outcome'] == 'policy-excluded' else
               (xml_exception_type, 'System.FormatException'))
    require(evidence['ExceptionType'] in allowed, 'candidate exception type/outcome')
    if evidence['ExceptionType'] == xml_exception_type:
        require(evidence['LineNumber'] is not None,
                'candidate XmlException coordinates missing' if xml_exception_type == 'System.Xml.XmlException'
                else 'candidate XmlProcessingException coordinates missing')
    else:
        require(all(evidence[k] is None for k in ('LineNumber', 'LinePosition', 'SourceUri')),
                'candidate non-XML exception location')


def validate_case_status(case, target):
    """Validate observation consistency, not selection or execution authenticity."""
    status, sha = case['Status'], case['InputSha256']
    require(status in {'applicable', 'not-evaluated', 'pass', 'fail', 'policy-excluded',
                       'not-applicable', 'optional', 'unverified', 'unresolved',
                       'harness-error', 'not-run'}, 'unknown status')
    require(status not in {'pass', 'fail'} or sha is not None,
            'pass/fail requires an input hash')
    inventory = status in {'applicable', 'not-evaluated'}
    require(not inventory or sha is None, 'inventory status requires a null input hash')
    if sha is not None:
        require(status in {'pass', 'fail', 'policy-excluded', 'unverified', 'harness-error'},
                'input hash requires an execution status')
    if sha is not None or inventory:
        require(case['CoverageStatus'] == 'applicable' and
                target.startswith('NS') == case['Attributes'].get('RECOMMENDATION', 'XML1.0').startswith('NS'),
                'observation outside applicable recommendation family')
    execution = 'not-run' if sha is None else {'pass': 'pass', 'fail': 'mismatch',
                'policy-excluded': 'policy-excluded'}.get(status, 'indeterminate')
    require(case['ExecutionStatus'] == execution, 'execution/status/hash disagreement')


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def encode(value):
    return json.dumps(value, ensure_ascii=True, sort_keys=True, separators=(',', ':')).encode()


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, 'duplicate JSON key')
        result[key] = value
    return result


def read_regular(path, limit):
    # Only explicit CLI inputs are opened. Returned paths and URIs are inert metadata.
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, 'rb') as stream:
        require(stat.S_ISREG(os.fstat(stream.fileno()).st_mode), 'input is not regular')
        raw = stream.read(limit + 1)
    require(len(raw) <= limit, 'input size limit')
    return raw


def load(path):
    raw = read_regular(path, LIMIT)
    return json.loads(raw, object_pairs_hook=unique), digest(raw)


def references(raw):
    """Accept only whole numeric bracket groups, including comma lists; never ranges."""
    groups = re.findall(r'\[([^\[\]]*)\]', raw)
    remainder = re.sub(r'\[[^\[\]]*\]', '', raw)
    if '[' in remainder or ']' in remainder or any(
            not re.fullmatch(r'[1-9][0-9]*[a-z]?(?:\s*,\s*[1-9][0-9]*[a-z]?)*', g)
            for g in groups):
        return None
    return list(dict.fromkeys(k.strip() for g in groups for k in g.split(',')))


def citation(attrs, profile, productions):
    raw = attrs.get('SECTIONS', '')
    keys = references(raw)
    result = {'RawSections': raw, 'ProductionKeys': keys, 'ExactRuleKeys': []}
    recommendation = attrs.get('RECOMMENDATION', '')
    family = 'NS1.0' if profile == 'NS10-ed3' else 'XML1.0'
    if keys is None:
        status = 'ambiguous'
    elif not keys:
        status = 'section-only' if raw else 'unmapped'
    elif recommendation != family or attrs.get('VERSION', '1.0') != '1.0':
        status = 'historical-or-other-recommendation'
    else:
        # EDITION describes test applicability, not the edition of SECTIONS.
        # No original citation-edition authentication is supplied by this catalog.
        status = 'historical-or-edition-unspecified'
    result['Qualification'] = status
    if profile == 'XML10-ed5' and keys:
        result['OriginalEditionNames'] = {k: HISTORICAL[k] for k in keys if k in HISTORICAL}
    return result


# Finite manual review: original.zip bytes/catalog and CorpusTransportAgreementTests.cs.
# These links are separate from original SECTIONS and assert no behavioral outcome.
CURATED_TRANSPORT = {
    'element00': ('f9563abe795688eee11e9a539c0354d94cfa29cb4c5b8a61472a836d514be7b2', '42',
                  'Incomplete </ro cannot satisfy ETag.'),
    'element01': ('780843fa74b925d3e2acd01a7da7b57280269f59914e9998de820794c6c8ace3', '42',
                  'Incomplete </root lacks the closing > required by ETag.'),
    'encoding01': ('043f475ac7c359f65b90dbb2117137e1fe213e5a8ac5d32c57a785c9a840a20c', '81',
                   'Leading space in encoding name violates EncName.'),
    'hst-lhs-007': ('0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce', '80',
                    'EncodingDecl is the related grammar; BOM/declaration conflict is section 4.3.3 prose, '
                    'not a violation of production 80 syntax. Byte Stream only; decoded text is not evidence.'),
    'o-p01pass1': ('e0bfacb4b8b716ada376d5802561c258da58c56795d3ba1255430f7c8052491d', '1',
                   'Document with no prolog; optional prolog is compatible with document grammar. '
                   'TYPE=invalid is not not-wf; nonvalidating ordered events are the fixture oracle.')
}


# Original ZIP/catalog review against the exact dated REC snapshots.
NAMED_SOURCES = {
    'XML10-ed5': 'f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec',
    'NS10-ed3': 'b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8'
}
# Production keys are numbers; unlike named constraint keys they are not REC anchors.
CURATED_PRODUCTIONS = {
    'not-wf-sa-074': {
        'Member': 'xmlconf/xmltest/not-wf/sa/074.xml',
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': 'not-wf', 'ENTITIES': 'none', 'ID': 'not-wf-sa-074',
                              'URI': 'not-wf/sa/074.xml', 'SECTIONS': '4.3.2'},
        'Sha256': '71c02ff05652c206803bc2d2051fae75210bcfb5921dc6be448ef32c77051c5f',
        'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '43',
        'Expectation': 'production-violated',
        'RequiredCompanions': [],
        'AdditionalRules': [{'Kind': 'production', 'Key': key, 'Expectation': 'production-satisfied',
                             'Rationale': reason} for key, reason in (
            ('9', 'The quoted EntityValue permits the literal markup characters in </foo><foo>.'),
            ('71', 'The internal general entity declaration of e is locally well spelled.'),
            ('68', 'The content reference &e; matches EntityRef independently of the replacement boundary.')
        )],
        'Rationale': 'Section 4.3.2 requires the internal general entity replacement text itself to match content. </foo><foo> starts with an unmatched end-tag; the surrounding document cannot supply its start-tag.'
    },
    "x-rmt-008b": {
        "Member": "xmlconf/eduni/errata-4e/008.xml",
        "Catalog": "xmlconf/eduni/errata-4e/errata4e.xml",
        "CatalogAttributes": {
            "VERSION": "1.0",
            "RECOMMENDATION": "XML1.0-errata4e",
            "SECTIONS": "2.8 4.3.4",
            "URI": "008.xml",
            "ID": "x-rmt-008b",
            "TYPE": "valid",
            "EDITION": "5"
        },
        "Sha256": "47edc0a393831164e8d8003cb2581903dfd86f7d6639e4dd19a9b25fce013fbf",
        "Profile": "XML10-ed5",
        "Kind": "production",
        "Key": "26",
        "RequiredCompanions": [],
        "AdditionalRules": [
            {"Kind": "production", "Key": "23", "Expectation": "production-satisfied",
             "Rationale": "The original <?xml version=\"1.7\"?> has required VersionInfo and no optional EncodingDecl or SDDecl; it satisfies local XMLDecl syntax in Fifth Edition."},
            {"Kind": "production", "Key": "24", "Expectation": "production-satisfied",
             "Rationale": "The original space followed by version=\"1.7\" has S, literal version, Eq and a matching quoted Fifth Edition VersionNum; local VersionInfo syntax is satisfied."},
            {"Kind": "production", "Key": "28", "Expectation": "production-satisfied",
             "Rationale": "The actual original retains <!DOCTYPE foo [ <!ELEMENT foo ANY> ]> with whitespace/newlines: Name foo, no ExternalID, and a legal internal subset. Local doctypedecl syntax is satisfied; this is not a DTD-free derivative or parser acceptance."}
        ],
        "Expectation": "production-satisfied",
        "Rationale": "The original declaration's version 1.7 matches Fifth Edition VersionNum '1.' [0-9]+. This is production relevance, not a WFC/VC or a parser execution verdict; the same member has a distinct earlier-edition catalog selection x-rmt-008."
    }
}



# Original IBM P01/P02: document order, literal Char samples and byte decoding.
for production, suffix, sha in (
    ('01', 'n01', '89ba035677a15cf30d07757895745d0677a3bbea5e4818ef260802e549f4daea'),
    ('01', 'n02', '0ef0f0144bd9b375e888024b1aadf47fac301aca24f2603454f85f94be947616'),
    ('01', 'n03', '0248171bcc91fbdc0c653dd2aa11598b5a279257eaf25c5638f64313a62b882a'),
    ('01', 'v01', '7536063c2b83f1734324f4f864c1cfbd5881d1320be1c8cb74d0556a09109e7d'),
    ('02', 'n01', 'f4b16a2a0af3cf1ffce01b9a341adbcd8964b177fdb8a6bfd3c33448dee78f47'),
    ('02', 'n02', '06eb46c83d1a7f4d998ecb62061b86294af214f467a2a77a8ca9f4108f7423d8'),
    ('02', 'n03', 'c7b4b06911758fcce75b26b9bbaa9a0bb68c1358f21c6069756679d1cba822c1'),
    ('02', 'n04', '6b16d8f0bc29da68c5bbb79c7d339f8c22fefab25f344c45442384c7a723fc1e'),
    ('02', 'n05', '1d4b781380f769eef9f601c001f9466efed80ceb91186becca0c4a3cbcfbbdcc'),
    ('02', 'n06', 'af0f12706baf550be333c71fd2ae5600bcc1c55bb0393751ea53fe42218ed340'),
    ('02', 'n07', '551930a075360e9ae2199f0a158f4ed226ed45694f65901458ecd17aab7de2ee'),
    ('02', 'n08', 'a85c27078e4b58dded8a25fbec54091ba1494753bfbd7d28c266f34acb2691c5'),
    ('02', 'n09', 'b23c92a80d3084ea76d50936746d47410033a38577f533f2ca690ce43952c11b'),
    ('02', 'n10', '60265394e3ccf7dfd1d9a3a14213327ab90634c44ed4e182b47ecd2254fe2f7e'),
    ('02', 'n11', '4c5be008c6c1a7309101c9739f80622dd0147bcf41e7a8fd3f79516116894d0e'),
    ('02', 'n12', '72f0947ba7ac90b59a9c6793b7c8004bace19f7b7a43858eb957738ae54eb611'),
    ('02', 'n13', '4a37e6087686d910819c928ff89c56a555ea67cd2aec049d781b39f9011b3a78'),
    ('02', 'n14', 'ea6348f7fe58d10fa5ceff3fad01524f86437d2cfee02cc2b6fbf81dd4b822f6'),
    ('02', 'n15', 'b23ffefeecef4781b3c286ccc9bd513afa14f54f7b1d84d55577fa920227201c'),
    ('02', 'n16', 'b7ed47d43594bfc8dd580717f6163bc9d1590b37eb2ebc515cc6727c91fdd380'),
    ('02', 'n17', 'c167f6162b85fd2f3c1b31d26ed6159ad2d8e1aa6010db45c318055e504da09c'),
    ('02', 'n18', '6e1064cea63bb134e76bf4b78f6310759f3e0a41bc62c2f3906db6a9c72b537e'),
    ('02', 'n19', '319cab8264fe5d0b3437355c02363bef51da38fba7ac926b4e82f16af0dfaa65'),
    ('02', 'n20', 'fb9418486fd8d6a8ab48496c62191d67ca3453a89aec59206ad836df973c2c2e'),
    ('02', 'n21', 'fc59674ed25dfb295214ca245ec618e0499e47f685320451c494a96be69dfc6d'),
    ('02', 'n22', 'c81730bbfd48a151ed4279f602fdb5615a2bc3eeed4cba12b674dcd207df127f'),
    ('02', 'n23', 'b4f9ce7e2346b1546675a8adb80c04a63c0e32cc24280d709074cf387330b2c2'),
    ('02', 'n24', '714e4753264446d69559deed3c7c91ee22e87674bff8194863d1858c44d71615'),
    ('02', 'n25', '1028ec6094e32b1b73604eb5855e3b60fbe34755746e09ee233a36a0324cb9b8'),
    ('02', 'n26', '18b8610288de914bb363f00e45c31143049a956cfff0e142c947bcc7705efdcf'),
    ('02', 'n27', '3da7108a4469c8ccfdf3401b226754fd8a6cb435e1a5ed63aaaab03fd83e8670'),
    ('02', 'n28', '307936c665b188d11f03710ee054f8b9bb5bef12ef0cea34e53cbaa41e7ef8f9'),
    ('02', 'n29', '81c45c84dbc425ca2b78d0061e13faa9bdce64b6747166f928b5d060c070b166'),
    ('02', 'n30', 'afe118d3dd5945076d0550814e4b8eaa9cfa447251f2101999a012afa5184ab1'),
    ('02', 'n31', '067ed3413409308bb8848647fdf8010bf3cd768bcd6cc55951733ec205126ab5'),
    ('02', 'n32', '4e01b8688ca36690d4270fee06e246ce4c6f346289a60b8c647fb579ecfcaf97'),
    ('02', 'n33', 'a63cc4c1af4b9a6dc63219a567c2a60d4ae3c9cf639b71655e768982e37ad219'),
    ('02', 'v01', '5baa979a00fc368794a8fa26e7003990dabacad90030ccdea575863f3fa72e9a'),
):
    category = 'valid' if suffix == 'v01' else 'not-wf'
    uri = f'{category}/P{production}/ibm{production}{suffix}.xml'
    case_id = f'ibm-{category}-P{production}-ibm{production}{suffix}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'none', 'SECTIONS': '2.1' if production == '01' else '2.2'}
    key = str(int(production))
    expectation = 'production-satisfied' if category == 'valid' else 'production-violated'
    if production == '01':
        rationale = {
            'n01': 'The XML declaration, doctype and comment form a prolog but no required root element follows.',
            'n02': 'The doc root precedes the XML declaration and doctype. After the root, [1] permits only [27] Misc, not a late prolog.',
            'n03': 'After the doc root, the PI is acceptable trailing [27] Misc; the second title root is not. The later PI does not repair the multiple roots.',
            'v01': 'XML declaration, comment, doctype, comment and PI form the prolog, followed by the single animal root and trailing comment/whitespace Misc. This satisfies [1] order, not a validation or content-model verdict.'
        }[suffix]
        if suffix == 'v01':
            attrs['OUTPUT'] = 'valid/P01/out/ibm01v01.xml'
    elif suffix == 'v01':
        rationale = (
            'The physical tab terminates the PI target NAME_09-; all later scalar samples are PI data, not a NameChar range witness. '
            'Both _0A- and _0D- labels are followed by physical CRLF, not separate literal LF and CR samples; section 2.11 normalizes CRLF to LF. '
            'Actual data samples include space, U+D7FF, U+6C0F, U+E000, U+FFFD, U+EFFE, U+10000, U+10FFFF and U+8FFFF, all allowed by [2]. '
            'This is finite Char evidence, not coverage of every value in the labeled ranges.'
        )
    else:
        number = int(suffix[1:])
        if number <= 29:
            scalar = list(range(9)) + [11, 12] + list(range(14, 32))
            rationale = (
                f'The comment contains literal U+{scalar[number - 1]:04X}, excluded by [2] Char. '
                'It is not a character reference; comments do not exempt literal controls from Char.'
            )
        elif number <= 31:
            expectation = 'encoding-fatal-before-grammar'
            octets = 'ED A0 80' if number == 30 else 'ED BF BF'
            label = 'D800' if number == 30 else 'DFFF'
            rationale = (
                f'The comment sample bytes {octets} attempt the surrogate code point U+{label}; '
                'strict UTF-8 decoding fails, so there is no decoded surrogate scalar to pass to a Char detector. '
                'With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error. '
                '[2] is contextual only: no decoded character exists for grammar assessment.'
            )
        else:
            scalar = 'FFFE' if number == 32 else 'FFFF'
            octets = 'EF BF BE' if number == 32 else 'EF BF BF'
            rationale = (
                f'The comment sample {octets} is legal UTF-8 decoding to U+{scalar}, a Unicode scalar excluded by [2] Char. '
                'Unlike n30/n31 this is an XML character restriction, not malformed UTF-8.'
            )
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': key,
        'Expectation': expectation,
        'Rationale': rationale + ' Static original-byte review only; original catalog outcomes retained. No runtime, validation, diagnostic-order or output-comparison credit; no companion or unselected OUTPUT inferred.'
    }




# Original XMLTEST [2] selections: literal characters, references and decoding are distinct.
# Existing transport/IBM observations are not identities for these original selections.
for number, sha, rationale in (
    (30, '63ff689d7e5d0e6b0f0afc98ff6ddccdfa8b6b477ddf99e8e223e1c20de133e3',
     "Literal U+000C in doc character data is excluded by [2]."),
    (31, '9c853519244a324ea772c307711046072f548243547212fe08dbb30a193970fa',
     "Literal U+000C in PI data inside doc is excluded by [2]; PI data is not exempt."),
    (32, 'dc5c16b1253363c0212f47f51a0c3da5a61f0b5938aef8fa6d23e15e3bb33048',
     "Literal U+000C in a comment inside doc is excluded by [2]; comments are not exempt."),
    (33, 'f8436a3c9a4c8c313a19cc972f864119449e02cd2c1383e82fbafefb72ee8e13',
     "Literal U+001B in doc character data is excluded by [2]."),
    (34, '6f0147ad1e4d63f632faaf730a70d0d1cabd7e9555c3aa7fbcb011820a67a21a',
     "Literal U+000C follows doc in both start-tag and end-tag. It is excluded by [2], not XML [3] S or [4a] NameChar; the actual context is tag syntax, not character data."),
    (142, 'db8a7573e86d46f19ce04c84f9a40b79e2dfbe4ab6cbf53ec81b3af74282be45',
     "Content reference &#0; denotes excluded U+0000."),
    (143, '014439478205426e64f12acfcfd4d7150cdcce4a7ec526e07c1795c7cdfd5bfc',
     "Content reference &#31; denotes excluded U+001F."),
    (144, 'b63175e7d4d24ba52bd90218a17cb91a04401852bd98cf56009377d2fe364389',
     "Content reference &#xFFFF; denotes excluded U+FFFF."),
    (145, 'c0101e48691381570e0e38756ecb49914468ff9c75c1793bb297e0a0fd8bd66d',
     "Content reference &#xD800; denotes an excluded surrogate value, not half of a decoded UTF-16 pair."),
    (146, '67dfc896b4e0e9d6729f83dbe754813a70ab3f9ed7cc7585bc68cd055afdc2f0',
     "Content reference &#x110000; denotes a value above the [2] maximum U+10FFFF."),
    (166, '564fd583fa38e5b16f3fe031d7565d654b9f60878e3f12c3f600116be855f7e6',
     "EF BF BF in doc character data decodes as literal U+FFFF, excluded by [2]."),
    (167, '69e952c15060607f73c7e423eac273c6410c8c77696f6a105c48ee7779ebdb14',
     "EF BF BE in doc character data decodes as literal U+FFFE, excluded by [2]."),
    (168, '40d90de8bc80dbe5d3a10a9725c5eda7403f731e4821fe6463dfe11ea245d491',
     "ED A0 80 in the apparent doc content attempts U+D800, a surrogate, and fails strict UTF-8 decoding."),
    (169, '2ad5d77ddd29d4766aaf0bc354860e17320636446ddea021b6c7966aedba8766',
     "ED B0 80 in the apparent doc content attempts U+DC00, a surrogate, and fails strict UTF-8 decoding."),
    (170, 'd9751d2911ae4c32b2374f0f44019c8f4debf953e89bda7ac40abe3b61e6b489',
     "F7 80 80 80 in the apparent doc content attempts U+1C0000 under historical UTF-8 arithmetic, above Unicode U+10FFFF, and fails strict UTF-8 decoding."),
    (171, '22e29bef8f4516752ce50e4a6f396ae94dcd1bbb1d225d28a242f78c48850b18',
     "EF BF BF in a prolog comment decodes as literal U+FFFF, excluded by [2]."),
    (172, '733ac4487b4011c604651aa2598ba3d97fbaa5b3e44576eafa5f2f721a26a6d1',
     "EF BF BF in prolog PI data decodes as literal U+FFFF, excluded by [2]."),
    (173, 'a0d52ffba68e2c8d02f18fb9ea783a04f420f5a16d449243339168bdd50b8ace',
     "EF BF BF in the explicit attribute a value decodes as literal U+FFFF, excluded by [2]."),
    (174, '3652c7d7aee1d19b10a5ab9fafd54a87b4da4b20b3a9ba26cdc29d4b93efa677',
     "EF BF BF in doc CDATA decodes as literal U+FFFF, excluded by [2]; CDATA does not exempt it."),
    (175, 'f8cc7fab6e2eddc771a93ed7285fb4b51306923cb3af26c16aa4dcd995e12104',
     "EF BF BF in the internal parameter entity e EntityValue decodes as literal U+FFFF, excluded by [2]. The entity is never referenced; non-use does not excuse the illegal literal in the declaration. Catalog ENTITIES=none is retained, not interpreted as absence of an internal DTD."),
    (177, 'da1089bae8fde1f3b737f4a20ee603468bc956331acde27bfd4f4a1aa05700fa',
     "EF BF BF after A in doc character data decodes as literal U+FFFF, excluded by [2]. The internal DTD does not exempt it."),
):
    case_id = f'not-wf-sa-{number:03}'
    reference = 142 <= number <= 146
    decoding = number in (168, 169, 170)
    attrs = {'TYPE': 'not-wf', 'ENTITIES': 'none', 'ID': case_id,
             'URI': f'not-wf/sa/{number:03}.xml', 'SECTIONS': '2.2 [2]',
             'NAMESPACE': 'yes'}
    qualification = (
        ' All original bytes are ASCII and decode successfully. The reference lexically satisfies [66] CharRef, but WFC Legal Character requires its referred value to match [2]; there is no illegal literal character in these bytes.'
        if reference else
        ' No BOM or encoding declaration is present. Section 4.3.3 requires UTF-8; these ill-formed code units are fatal before grammar. No decoded character exists for [2] assessment; the historical catalog character label is not a Fifth Edition decoding verdict.'
        if decoding else
        ' No BOM or encoding declaration is present; the bytes decode as UTF-8 under section 4.3.3. This is an illegal literal XML Char, not a decoding failure or character reference.'
    )
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/xmltest/' + attrs['URI'],
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [],
        'Kind': 'production', 'Key': '66' if reference else '2',
        'Expectation': ('production-satisfied' if reference else
                        'encoding-fatal-before-grammar' if decoding else 'production-violated'),
        'Rationale': rationale + qualification +
                     ' Original catalog TYPE and edition-unspecified SECTIONS are retained separately from this Fifth Edition adjudication. No OUTPUT is selected. Static original-byte relevance only; no runtime, diagnostic-order, validation or output-comparison credit.'
    }
    if reference:
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'WFC', 'Key': 'wf-Legalchar', 'Expectation': 'constraint-violated',
            'Rationale': rationale + ' The ASCII reference spelling satisfies [66], independently of its prohibited referred value under [2]. Static source relevance only; no decoding failure, execution or diagnostic credit.'
        }]


# Cataloged XML10 P04/P05 only: historical P04 NameChar is Fifth [4a], not [4].
# P05 n04/n05 are uncataloged ZIP members; there are no cataloged P06-P08 cases.
for production, suffix, sha, sample in (
    ('04', 'n01', 'efc4ccb960e13f0a5f9f862704c96de7aa461ea206f6b66dd86a4f787cd331de', '!'),
    ('04', 'n02', 'bd935f95ea719c7eba17bbaf92a335f5e68de86cabff81ebe559bd00eb311bd5', '('),
    ('04', 'n03', '1a73845961b7a0e7a16c16176dfdf4497176cd3341360cad43932c3e623e3741', ')'),
    ('04', 'n04', '562e281b52ca5b6582296b21654fa430442ca17f633e1f6ab69401c1a7286daf', '+'),
    ('04', 'n05', '9c1713f84a71398568491ed5cb0dfce0d77c760438c801cca1cda262414230da', ','),
    ('04', 'n06', '16b5c191ab0d9219f44ea619306f885603dea4f634037c07291d8e32d7dec5b6', '/'),
    ('04', 'n07', 'e30b275b272829ab6a72fcca55a06fd5b03c9af21e7089b029ad269399fba0bc', ';'),
    ('04', 'n08', 'e8fab653bea480419e00fa0a8ba1b19e6057f88fd400943108926950df4fc9ef', '<'),
    ('04', 'n09', '19054bf5d837ba7325d5b8222c799e15e613efb880117d0059a7c52cd8884650', '='),
    ('04', 'n10', 'ec68b08240428960896dbdb890a556f6ddb59fba51a1f187baef06116a11743f', '?'),
    ('04', 'n11', '147414132e23f9351dfd474f4a906cef4b32fbf20cab655d690b1ac2b5fcf96c', '['),
    ('04', 'n12', '85eea00a5578f1d66901e4b7b4546892329d2771fd9545b4ce180c4619a692e6', '\\'),
    ('04', 'n13', '606f18e81e3231f51d349c6df902198bea4341026a5301b507a2b66b50dd654a', ']'),
    ('04', 'n14', 'fc354f87dfdee3b39486fdd7a10ffc88cb6696d956b448b7e5e9872dff6742ab', '^'),
    ('04', 'n15', 'f220c69df40a8478cf5af90b20a65de6cd29b129df410a638a100424157eee87', '`'),
    ('04', 'n16', '954165b9041d8095213859eabc1060a107ed5eb238d503b0d57f2f52b03f53fb', '{'),
    ('04', 'n17', 'f63d89162ca8e8434d298e1c09a9a23b400c1ec489907dc4953b70b3b6194e9c', '|'),
    ('04', 'n18', 'f95f7f3fd24cfd148d78cab8f588bcebc7313fae88847a7fec37272045fdfa4f', '}'),
    ('05', 'n01', 'a4a06af57fb68b0c3d3ff589bc7b04d822d04ffe987289ab0788e963c138e0d6', '.'),
    ('05', 'n02', 'fa698bb1bc2a4d0b24c130f6928fa44af0eccd6c23d1f6b1027103e7ff66f722', '-'),
    ('05', 'n03', '2d9323b45a89b3110d3df140dcee0b6b58d0c045910cf287749bba120c6fee9d', '5'),
):
    uri = f'not-wf/P{production}/ibm{production}{suffix}.xml'
    case_id = f'ibm-not-wf-P{production}-ibm{production}{suffix}.xml'
    if production == '04':
        rationale = (
            f'The appended {sample!r} (U+{ord(sample):04X}) is excluded by Fifth [4a] NameChar; '
            'the full IllegalNameChar-plus-sample spelling fails [5], but the prefix IllegalNameChar '
            'is a legal [5] Name starting with [4] I. Historical P04 NameChar must not be read as Fifth [4] NameStartChar. '
            'In <!ELEMENT the sample cannot replace required S before EMPTY. '
        )
        if sample == '[':
            rationale += ('In <!DOCTYPE IllegalNameChar[ [, the first [ legally opens intSubset immediately '
                          'after Name (S is optional); the second [ is not markupdecl or DeclSep under [28b]. '
                          'In the empty-element tag [ cannot follow Name under [44]. ')
        elif sample == '/':
            rationale += ('In DOCTYPE / is not a permitted post-Name delimiter; in <IllegalNameChar//> '
                          'the first / could start the /> close, but the next / is not >. ')
        else:
            rationale += (f'In DOCTYPE {sample!r} is not a permitted post-Name delimiter; '
                          'in the empty-element tag it is neither S nor the start of />. ')
        key = '4a'
        related = [('5', 'production-violated'), ('28', 'production-violated'),
                   ('45', 'production-violated'), ('44', 'production-violated')]
        if sample == '[':
            related.append(('28b', 'production-violated'))
    else:
        rationale = (
            f'The initial {sample!r} (U+{ord(sample):04X}) satisfies [4a] NameChar but not [4] NameStartChar. '
            'Thus the attempted Name fails [5] at its initial character in DOCTYPE, element declaration '
            'and empty-element tag. All remaining characters are legal NameChars; the trailing dot or '
            'hyphen in n01/n02 is legal as a continuation. These are legal [2] XML Char values, '
            'not forbidden XML characters; [5] restricts Names rather than all XML text. '
        )
        key = '5'
        related = [('4', 'production-violated'), ('4a', 'production-satisfied')]
    rationale += ('Static original-byte syntax review against the pinned XML10-ed5 REC only; '
                  'no error-priority, parser, validation or output-comparison verdict. '
                  'Exact catalog attributes retained; no companion or OUTPUT inferred.')
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri, 'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': 'not-wf', 'ID': case_id,
                              'ENTITIES': 'none', 'SECTIONS': '2.3'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': 'production-violated', 'Rationale': rationale,
        'AdditionalRules': [
            {'Kind': 'production', 'Key': related_key, 'Expectation': expectation,
             'Rationale': rationale}
            for related_key, expectation in related
        ]
    }


# Original IBM P85-89 positives: full UTF-8 PI targets, not comment range counts.
# Every scalar was checked by position against the pinned Fifth Edition REC.
for production, sha, length, nonascii, distinct, start_tail, char_only in (
    ('85', '5eb2d6e9ee18fdc1d5afb89d93dfa6bdccd2ee914826211b68842fb1e94f46a4', 3381, 496, 460, 1645, 1735),
    ('86', 'a6161fd791ec42e4e40e7256addaea134167f4fe3dc7e95817a9123dacd08de0', 53, 7, 7, 21, 31),
    ('87', '8bfae28f6ebeeefcb6587067e321b0a8c38d68a225a8f463c7d9209e1cf5a17e', 1551, 227, 210, 763, 787),
    ('88', 'fb21e0926240e29823186846852834b31dcab9b274d9bb48378c7b65a7e5dcb3', 307, 42, 42, 156, 150),
    ('89', 'b074dc6a46d2445ce31f6bfdc50b810758cdf2780a105d0fe76afb9f98045ee7', 118, 17, 16, 51, 66),
):
    case_id = f'ibm-valid-P{production}-ibm{production}v01.xml'
    uri = f'valid/P{production}/ibm{production}v01.xml'
    rationale = (
        f'The complete decoded UTF-8 PI target has {length} scalars, including '
        f'{nonascii} non-ASCII occurrences ({distinct} distinct). Its first scalar '
        f'is U+004E N, satisfying [4] NameStartChar; all {length - 1} subsequent '
        f'scalars satisfy [4a] NameChar ({start_tail} also satisfy [4], '
        f'{char_only} satisfy only [4a]). Thus the full target satisfies [5] Name '
        'and is not any case variant of xml, satisfying [17] PITarget. '
        f'Appendix B retains {HISTORICAL[production]} for historical reference; '
        'the Fifth Edition name grammar does not use it. These non-ASCII samples occur after the initial N. '
        'For example, P87 U+0300/U+0345/U+0322/U+0360/U+0361 and P89 U+00B7 '
        'are continuation-only; non-ASCII digits in P88 fall within Fifth Edition '
        'NameStartChar ranges but occur after the initial N here. '
        'Catalog ENTITIES=none and no OUTPUT attribute are retained exactly; '
        'no companion or output is inferred. Static original-byte rule review only, '
        'not a native/candidate execution, validation or output-comparison verdict.'
    )
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': 'xmlconf/ibm/ibm_oasis_valid.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': 'valid', 'ID': case_id,
                              'ENTITIES': 'none', 'SECTIONS': 'B.'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '17',
        'Expectation': 'production-satisfied', 'Rationale': rationale,
        'AdditionalRules': [
            {'Kind': 'production', 'Key': key, 'Expectation': 'production-satisfied',
             'Rationale': rationale}
            for key in ('5', '4', '4a')
        ]
    }


# Six no-EDITION IBM negatives remain applicable to Fifth Edition names.
for production, suffix, sha, scalar in (
    ('85', 'n01', '0a4183c3a556d2543f3a3b8d09ee46341922a9bdc42895d6fb38240768a3baae', 'U+00D7 multiplication sign'),
    ('85', 'n02', 'd88a40c6eb54c12588a7dfaa4447c0c1e355a3fe33a64371dbad5602ea731d99', 'U+00F7 division sign'),
    ('88', 'n01', '089778077889979352920c662a27993645e5b2709554c690920722f9e9aba264', 'U+0029 right parenthesis'),
    ('88', 'n02', 'bbf5bd3c6a733b573913847c2293384462d32b3ef9b1604f607a76bf037b0256', 'U+003B semicolon'),
    ('89', 'n01', '6474a55f86ef0c2b42da515ff0d9faf42848e42a56041f77736cd293b16f348b', 'U+00B6 pilcrow sign'),
    ('89', 'n02', '3bae8cb0e4b8923b30dfec741076e7bcc34e959cb4590f9df5bd02c0cb3c01e2', 'U+00B8 cedilla'),
):
    case_id = f'ibm-not-wf-P{production}-ibm{production}{suffix}.xml'
    uri = f'not-wf/P{production}/ibm{production}{suffix}.xml'
    initial = production == '85'
    rationale = (
        f'Immediately after <?, {scalar} is excluded by [4] NameStartChar, '
        'so no [5] Name or [17] PITarget can start there and [16] PI cannot complete.'
        if initial else
        f'After <?_, {scalar} is excluded by [4a] NameChar, so the complete '
        'underscore-plus-sample spelling cannot satisfy [5] Name. The local _ '
        'prefix does satisfy [4] NameStartChar, [5] Name and [17] PITarget '
        '(it is not xml). But the next scalar is neither [3] S nor the start '
        'of ?>, so [16] PI cannot complete; [17] is not universally violated.'
    ) + (
        f' Appendix B retains {HISTORICAL[production]} for historical reference; '
        'the Fifth Edition name grammar does not use it. Exact catalog ENTITIES=none and absence of EDITION and OUTPUT '
        'are retained; no companion or output is inferred. Static original-byte '
        'rule review only, not a parser execution or output-comparison verdict.'
    )
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': 'not-wf', 'ID': case_id,
                              'ENTITIES': 'none', 'SECTIONS': 'B.'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '16',
        'Expectation': 'production-violated', 'Rationale': rationale,
        'AdditionalRules': [
            {'Kind': 'production', 'Key': key, 'Expectation': 'production-violated',
             'Rationale': rationale}
            for key in (('4', '5', '17') if initial else ('4a', '5'))
        ]
    }


# Original P39 elements: completeness, document placement and validity are separate.
for suffix, category, sha, expectation, rationale in (
    ('n01', 'not-wf', 'a433b646a25b77e666bcca176125976e67b70e4434a03931e82124966342581f',
     'production-violated', '<root>missing end tag reaches EOF without ETag; [39] requires a complete element.'),
    ('n02', 'not-wf', '3df6ec6396148f3e2be6df104e4e3e1d4fb49a6cfe7ff71fda3073017c518167',
     'production-violated', 'Leading prose missing start tag is followed by unmatched </root>; no STag or complete [39] root exists.'),
    ('n03', 'not-wf', '8e325b382a1362fd39e4a9d84dd5bc56701fdaddd752019c4c096b4c72c694b7',
     'production-violated', '<root> reaches EOF without ETag. Its content includes whitespace and the actual comment <!--* Missing end tag and no content -->; the comment does not close the element.'),
    ('n04', 'not-wf', '6b20ef5c9186fb67e9b9efcf2a8b3b3b27337ec4c8d3329e7ec45d0f30326d7a',
     'production-violated', 'Stray </root> precedes <!--* Missing start tag and no content -->; neither the unmatched ETag nor the following comment supplies a complete [39] element.'),
    ('n05', 'not-wf', '93dadf82d7bfbfdb5a6ebb279629de7ddaf9042324bb31bd079ee58c586449b6',
     'production-violated', '</root>switched start and end tags<root> puts ETag before the later STag, which remains unclosed at EOF. This violates [39] ordering/completeness, not an imaginary unequal-name pair.'),
    ('n06', 'not-wf', '484e3610932e944e63f28e27f7bae455b711cbc2be4c902eaf5db49da8691ed3',
     'production-satisfied', '<root></root> is a complete [39] element with empty content; the following text content after end tag is a separate [1] document failure, not incomplete element syntax.'),
    ('i01', 'invalid', '76794feec48662ad3528208a47d0cec28d009ade3a9c38829fe48b3121f2415f',
     'production-satisfied', 'The elements are lexically complete under [39]; EMPTY a contains the literal text should not have content here, violating Element Valid rather than element syntax.'),
    ('i02', 'invalid', 'e78bdc014ac27db70264421087eaf58b932b6e81e55b1a00f66b9713215dcdc2',
     'production-satisfied', 'The elements satisfy [39]. Root has the required children a,b in order, but also non-S text root can\'t have text content, forbidden by its children model (a,b).'),
    ('i03', 'invalid', '183c901cebef7b2e15aaa3d95cda6b20c576271b576422e44265e41d72e69a80',
     'production-satisfied', 'The elements satisfy [39]. Mixed model b (#PCDATA|c)* permits text and c, but the later <a/> is not an allowed child type even though a is declared EMPTY.'),
    ('i04', 'invalid', '9e7df062d1c9b0450447e40b49f282f07f67cb2d3a993815f65af810f67ccd53',
     'production-satisfied', 'The elements satisfy [39]. The first c ANY contains declared EMPTY f, which is allowed; the later c contains undeclared d. ANY still requires child element types to be declared, so Element Valid is violated.'),
    ('v01', 'valid', '249c0d135c39a798381db9674381f37a8e8b0ae0db0fb14c15250451954ea499',
     'production-satisfied', 'All elements satisfy [39] and the reviewed Element Valid requirements: root has a,b; a and all f are empty; b contains text and c only. Both c are ANY with declared descendants. The d model ((e,e)|f)+ accepts its actual child sequence e,e,f as one (e,e) group then one f group. Both e are declared ANY: the first contains text no more children, the second a declared empty f. No undeclared descendant occurs.'),
):
    case_id = f'ibm-{category}-P39-ibm39{suffix}.xml'
    uri = f'{category}/P39/ibm39{suffix}.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': category, 'ID': case_id,
                              'ENTITIES': 'none', 'SECTIONS': '3',
                              **({'OUTPUT': f'{category}/P39/out/ibm39{suffix}.xml'}
                                 if category != 'not-wf' else {})},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '39',
        'Expectation': expectation, 'Rationale': rationale
    }
    if category != 'not-wf':
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'VC', 'Key': 'elementvalid',
            'Expectation': 'constraint-satisfied' if category == 'valid' else 'constraint-violated',
            'Rationale': rationale + ' Static DTD/content review only; no validator, diagnostic or nonvalidating execution credit.'
        }]
    elif suffix in ('n02', 'n04', 'n05', 'n06'):
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'production', 'Key': '1', 'Expectation': 'production-violated',
            'Rationale': ('After the complete root element, literal content after end tag is not Misc; [1] requires prolog element Misc*.'
                          if suffix == 'n06' else
                          'After the prolog, [1] requires one complete root element, not leading prose or an unmatched ETag. ' + rationale)
        }]


# Original P40 start-tags: raw section 3.1 is not an exact rule citation.
for suffix, category, sha, expectation, rationale in (
    ('n01', 'not-wf', '610fe19f4b5c56352e8b3d3dccbadebb574acd3ee80a22f46ecd39169ad550b8',
     'production-violated', 'In <attr1="any">, attr1 is a legal element Name, but the immediately following = cannot match (S Attribute)* S? or >. This is not simply a missing Name, despite the element text.'),
    ('n02', 'not-wf', 'a9f4bb97ba98d7716f14b406d810b8654ce87d181c2a2aa61b98253716f9525d',
     'production-violated', 'In <rootattr1="any">, the contiguous rootattr1 is a legal Name followed by an illegal =. The bytes do not separate root and attr1; no inferred token separation supplies S Attribute.'),
    ('n03', 'not-wf', 'cb27fa30d50e1a4e2d7afaaef19403e9503d7bd60408e36a13f6fe2cb79470fc',
     'production-violated', 'In <attr1="any" root>, attr1 is a legal element Name followed immediately by an illegal =, before the later root token. This is not simply a missing Name or an attribute preceding an absent Name.'),
    ('n04', 'not-wf', '2bd9b7fe217cb3518a48e5423eb8cd7b59608331473269775ac7a4772eaf7233',
     'production-violated', 'The original <!root attr1="any"> is not a legal STag opener: after <, ! cannot begin the required Name.'),
    ('n05', 'not-wf', 'c088bfac64b5c94c5298af74e2307be1f2f2ccc467660dd1011aa3bfbbab3ce2',
     'production-satisfied', 'The original <root attr1="any1" attr1="any2"> lexically matches [40], including two Attribute occurrences; raw duplicate names violate the separate WFC Unique Att Spec.'),
    ('v01', 'valid', '4cdae23c5fc5a3c5a21d62bfacfcbab0a8a551558ea43fd07811e419563452ca',
     'production-satisfied', 'The four b STag forms actually used are <b>, <b >, <b attr1="value1">, and <b attr1="value1" attr2="value2" attr3 = "value3">. The last has three attributes despite its text saying one attribute, and S on both sides of = in Eq. The internal DTD declares root (#PCDATA|b)*, b (#PCDATA), and attr1, attr2, attr3 as CDATA #IMPLIED; all three are explicitly used, without defaults. Catalog OUTPUT is historical only.'),
):
    case_id = f'ibm-{category}-P40-ibm40{suffix}.xml'
    attrs = {'URI': f'{category}/P40/ibm40{suffix}.xml', 'TYPE': category,
             'ID': case_id, 'ENTITIES': 'none', 'SECTIONS': '3.1'}
    if suffix == 'v01':
        attrs['OUTPUT'] = 'valid/P40/out/ibm40v01.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '40', 'Expectation': expectation,
        'Rationale': rationale + ' Static original-byte relevance only; no parser, DTD validation, canonical-output or runtime credit.'
    }
CURATED_PRODUCTIONS['ibm-not-wf-P40-ibm40n05.xml']['AdditionalRules'] = [{
    'Kind': 'WFC', 'Key': 'uniqattspec', 'Expectation': 'constraint-violated',
    'Rationale': 'The same raw attribute name attr1 occurs twice with values any1 and any2 in one start-tag. XML10-ed5 section 3.1 WFC Unique Att Spec forbids this independently of lexical [40]. This is neither a namespace-alias collision nor a DTD uniqueness validity constraint; no runtime verdict is claimed.'
}]


# Original P43 content: declaration syntax does not authorize placement in content.
for suffix, category, sha, rationale, lexical in (
    ('n01', 'not-wf', 'db1e3853a32e44a685266b48c105a47ede8fa35aec305a3adc04abe9fc9d2687',
     'Inside root, <!NOTATION nota1 SYSTEM "bogus.not"> cannot match any [43] alternative. The system literal is not a resource to retrieve.',
     (('82', 'NotationDecl'),)),
    ('n02', 'not-wf', '4fae79b65b4a830842f9cb88528311fba5d14294cdbb2e2bec686ac80d8b7bf2',
     'Inside root, <!ELEMENT ele1 ANY> cannot match any [43] alternative.',
     (('45', 'elementdecl'),)),
    ('n04', 'not-wf', '9c5d0308b5d47003890e494b1d9a0b85aa62eabe0cfd62249e8e2e4eb7b48178',
     'Inside root, <!ENTITY GE1 "This is an entity declaration"> cannot match any [43] alternative.',
     (('70', 'EntityDecl'), ('71', 'GEDecl'))),
    ('n05', 'not-wf', 'd3dddae38b0adbd00ddf892c8f752c268de8b3c9b5b515aed27e23c3e269dac4',
     'Inside root, <!ATTLIST root attr1 ID #IMPLIED> cannot match any [43] alternative.',
     (('52', 'AttlistDecl'),)),
    ('v01', 'valid', '3e1d2a88752f770395184806412614a8048bb1ab1e8439de72aefa80c2b95a05',
     'The original content matches [43]: root contains a and b; b contains CharData, a comment and c children. Literal %paaa; is CharData, not a PEReference in content, and needs no parameter entity declaration. Within c, <?PIcontent anyProcessingInstruction?> is PI and <!-- Comment content --> is Comment; &inContent; is an actual internal general entity Reference whose declared replacement text contains a b element, not escaped markup. Character Reference &#x41; yields A. The apparent HTML inside CDATA is text, not child elements. Historical OUTPUT retains the PI and expanded b child, omits comments, and escapes the CDATA markup. This is not an output-comparison or validity verdict.',
     ()),
):
    case_id = f'ibm-{category}-P43-ibm43{suffix}.xml'
    attrs = {'URI': f'{category}/P43/ibm43{suffix}.xml', 'TYPE': category,
             'ID': case_id, 'ENTITIES': 'none', 'SECTIONS': '3.1'}
    if suffix == 'v01':
        attrs['OUTPUT'] = 'valid/P43/out/ibm43v01.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '43',
        'Expectation': 'production-satisfied' if suffix == 'v01' else 'production-violated',
        'Rationale': rationale + ' Static original-byte relevance only; no parser, validation or runtime credit.'
    }
    if lexical:
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'production', 'Key': key, 'Expectation': 'production-satisfied',
            'Rationale': rationale + f' Only that exact declaration-shaped snippet lexically matches [{key}] {name}. This does not authorize its location inside root, install a DTD declaration, or establish validity; [43] remains violated.'
        } for key, name in lexical]


# Original P44 empty-element tags: raw section 3.1 is not an exact rule citation.
for suffix, category, sha, expectation, rationale in (
    ('n01', 'not-wf', '61fdd24bcb5f6e6d6cc2b723eae95b0167e72fe842013fcb5867d3fb77f13e48',
     'production-violated', 'The original < /> lacks the required element Name.'),
    ('n02', 'not-wf', 'd3df272e78d479d9dba38e61407f702bca86325eb0ec958550ba04abb71b1a4f',
     'production-violated', 'In <attr1="any" root/>, attr1 can match the element Name, but the immediately following = cannot match (S Attribute)* S? or the closing />; this is not simply a missing Name.'),
    ('n03', 'not-wf', '47d66d04488a9f2b292f4cdf313aa5db86cb445eced6ec2ec91dc6ac765078dd',
     'production-violated', 'The original <root attr1="any"\\> ends with a backslash and >, not the required />.'),
    ('n04', 'not-wf', 'ecaca90bce3f67d3548c80330bb67ebc2ca59e8430081d0ddb7fe1a9f70f3109',
     'production-satisfied', 'The original <root attr1="any1" attr1="any2"/> lexically matches [44], including two Attribute occurrences; raw duplicate names violate the separate WFC Unique Att Spec.'),
    ('v01', 'valid', 'cf9980cf3a4084d2ab3521b45baa17a520623a5b5bc3b3cd8e2f69184b3143d2',
     'production-satisfied', 'The four forms are <b/>, <b />, <b attr1="value1" />, and <b attr1="value1" attr2="value2" attr3 = "value3"/>. The last has S on both sides of = in Eq. The internal DTD declares b EMPTY and attr1, attr2, attr3 as CDATA #IMPLIED; all three are explicitly used, without defaults. Catalog OUTPUT is historical only.'),
):
    case_id = f'ibm-{category}-P44-ibm44{suffix}.xml'
    attrs = {'URI': f'{category}/P44/ibm44{suffix}.xml', 'TYPE': category,
             'ID': case_id, 'ENTITIES': 'none', 'SECTIONS': '3.1'}
    if suffix == 'v01':
        attrs['OUTPUT'] = 'valid/P44/out/ibm44v01.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '44', 'Expectation': expectation,
        'Rationale': rationale + ' Static original-byte relevance only; no parser, DTD validation, canonical-output or runtime credit.'
    }
CURATED_PRODUCTIONS['ibm-not-wf-P44-ibm44n04.xml']['AdditionalRules'] = [{
    'Kind': 'WFC', 'Key': 'uniqattspec', 'Expectation': 'constraint-violated',
    'Rationale': 'The same raw attribute name attr1 occurs twice with values any1 and any2 in one empty-element tag. XML10-ed5 section 3.1 WFC Unique Att Spec forbids this independently of lexical [44]. This is neither a namespace-alias collision nor a DTD uniqueness validity constraint; no runtime verdict is claimed.'
}]


# Original P45/P46 declarations: lexical grammar and EDUnique are separate.
for production, suffix, sha, rationale in (
    ("45", "n01", "f7d2c69a3bd1a8346319c382a23835525dfc5dd0787f60a74e28c49f43fe4a97", "<!ELEMENT (#PCDATA)> lacks Name before contentspec."),
    ("45", "n02", "8371a783bf6b889b79eabc0ac1f32ed29984ba2f3cbaaa543e34ff1dce847fa9", "<!ELEMENT aEle(#PCDATA)> lacks required S between Name and contentspec."),
    ("45", "n03", "a5bc9f156aff41f1f2a6e3752af4c36eada9f7f9db1eae7d71898fe54f72fd79", "<!ELEMENT root > lacks contentspec."),
    ("45", "n04", "d66906b382ece3b76cce074a5ba929e1ec6d5b58627c854fc84ee9dff5a88863", "<!ELEMENT root> lacks required S after Name and contentspec."),
    ("45", "n05", "58b658c4e1eb5c7f2af95a482e72a6104900bec8817103f1011635541571b6ff", "<!ELEMENT > lacks Name, the following required S and contentspec."),
    ("45", "n06", "ff83af8bf4cd784658017269789d61e81fd2cd5f3e39d27ec528d26c8d322e40", "<!ELEMENT (#PCDATA) aElement > reverses Name and contentspec; ( cannot begin Name."),
    ("45", "n07", "d05666aa40081389f57df86d320e239fe9d74c83e63a90b48d84c85394b8185f", "<ELEMENT aElement (#PCDATA)> lacks ! in the required <!ELEMENT opener."),
    ("45", "n08", "d182324afd15b59cead4ed7531a892bd41faff38fb16489e4cd9cb619e832087", "<!Element aElement (#PCDATA)> has wrong-case declaration keyword; <!ELEMENT is exact."),
    ("45", "n09", "af9d02185780abf796d80c29fb36943e996da5a001a2253de082c6a53ac18767", "<!element aElement (#PCDATA)> has wrong-case declaration keyword; <!ELEMENT is exact."),
    ("45", "i01", "679578ce6925617742664959d8de849614ac4bf7a8d02f1ca6cf77aed438978e", "The three separate not_unique declarations ANY, EMPTY and (b,b) each satisfy [45] and [46]. Repeated declaration is a separate EDUnique VC violation regardless of instance use; not_unique is unused. No first-binding validator behavior is inferred."),
    ("45", "v01", "6e3939c89e31b37951dfdb77a17d851d6e992d803192b580011376a1302231e2", "All declarations satisfy [45] and [46]: root (#PCDATA|b)*, b EMPTY (no space before > is required), and distinct unique, unique-, unique_, unique. each ANY. Attribute CDATA declarations are separate [52] syntax."),
    ("46", "n01", "2446aa10b7efd2f3688e4b1a1c75f54ba1113f1a3909e5529a9fc3b1c8bb658c", "The contentspec empty is not exact EMPTY; keywords are case-sensitive."),
    ("46", "n02", "fcad3e1c6ba3b1a824570661930877bd5fa06ea26efb2dbbca566344d39d74d5", "The contentspec Empty is not exact EMPTY; keywords are case-sensitive."),
    ("46", "n03", "2f891d05a995eee16722e299e5d9294b1438dc219df0fad2e4aaeb5c697ce617", "The contentspec Any is not exact ANY; keywords are case-sensitive."),
    ("46", "n04", "633e56e05e138f21b4bc8a846fda16908b40c5db3243961d9ac7c9dd01de8fb3", "The contentspec any is not exact ANY; keywords are case-sensitive."),
    ("46", "n05", "842b7906909d532deb19f6c61ebd5c4d5febbc0ba4dd8a43eb8e2112d170eb97", "The bare #CDATA is neither EMPTY nor ANY nor Mixed nor children. Mixed requires parenthesized #PCDATA, not #CDATA; children requires a parenthesized choice or sequence. This is element contentspec, not attribute CDATA."),
):
    category = {'n': 'not-wf', 'i': 'invalid', 'v': 'valid'}[suffix[0]]
    case_id = f'ibm-{category}-P{production}-ibm{production}{suffix}.xml'
    uri = f'{category}/P{production}/ibm{production}{suffix}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'none', 'SECTIONS': '3.2'}
    if category != 'not-wf':
        attrs['OUTPUT'] = f'{category}/P{production}/out/ibm{production}{suffix}.xml'
    expectation = 'production-violated' if category == 'not-wf' else 'production-satisfied'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production, 'Expectation': expectation,
        'Rationale': rationale + ' Static original-byte review only; no parser, validator, output comparison or execution credit.'
    }
    if production == '46' or category != 'not-wf':
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'production', 'Key': '45' if production == '46' else '46',
            'Expectation': expectation,
            'Rationale': rationale + ' [45] requires a [46] contentspec. Lexical judgment only, independent of validity.'
        }]
    if category != 'not-wf':
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'].append({
            'Kind': 'VC', 'Key': 'EDUnique',
            'Expectation': 'constraint-violated' if category == 'invalid' else 'constraint-satisfied',
            'Rationale': ('not_unique is declared three times, with ANY, EMPTY and (b,b); each is syntactically legal but the element type MUST NOT be declared more than once, even if unused.'
                          if category == 'invalid' else
                          'Every element type is declared once. unique, unique-, unique_ and unique. are four distinct Names, not duplicate declarations.') +
                         ' Static uniqueness review only; no validator or first-binding execution credit.'
        })



# Original P47/P48: occurrence suffix placement, not inferred validity.
for production, suffix, sha, rationale in (
    ("47", "n01", "65995314b5f053a275e6137a249e288775ad4940d51527bc585483fa15990791", "Bare + lacks the required choice or seq before the optional occurrence suffix."),
    ("47", "n02", "bb296f62a61457d53240c9d76f1fe54370e219128d5567f7003b01915921967f", "Bare * lacks the required choice or seq before the optional occurrence suffix."),
    ("47", "n03", "1a11b985cc1923992a2986a65f2c855df8de0aa1a0392269036535025e27a7c5", "Bare ? lacks the required choice or seq before the optional occurrence suffix."),
    ("47", "n04", "fcc63cf079d3875c3a78da7a535f290fbcc054e7591173c3d6dc97755a30e731", "In *(a,a), * precedes rather than follows the sequence; no initial choice or seq matches."),
    ("47", "n05", "c7473fe56df35b665459e204dfcc12e9146e61cb813f6e09c0dc6c8d9d3f00d8", "In +(a|a), + precedes rather than follows the choice. This lexical failure does not require a determinism judgment about the later group."),
    ("47", "n06", "21a45e113990dffe1537e63d26b1fc7d599906ef1383e833a873cfbcb08d9319", "In (a,a)^, (a,a) is a legal [50] seq, with two legal Name particles; ^ is an illegal suffix, not a malformed particle inside that group."),
    ("48", "n01", "1ef74f473fb2a68c8458c7a6a29e0491caed12fdaa3ebc6a7dd4616782c5d6b9", "In ((a,a)|+), the second choice branch is bare + without Name, choice or seq; the preceding (a,a) is a legal sequence particle."),
    ("48", "n02", "dc590d41a36f6fd5db8e6a91c9fbd63f6ea6bab8cdf7a6ff2d45bff7e3d1ed01", "In (*), the sole sequence particle is bare *, lacking Name, choice or seq."),
    ("48", "n03", "3ca557103473d059d50ee5880f2b012a9311bc4a14f696638434fe95215f446f", "In (?|(a,a)|a), the first choice branch is bare ?, lacking Name, choice or seq."),
    ("48", "n04", "4fc82e53e671e76420e0f568fd00fa0a08695d842b00a79c77ac77ca519ce170", "In (+(a,a)|a), + wrongly precedes the first branch sequence instead of following it."),
    ("48", "n05", "a23335632c18271b6e3430c660fa5e94f2711c105a5de87dea5cffbd477b97a9", "In (*(a|b),a), * wrongly precedes the first sequence particle choice instead of following it."),
    ("48", "n06", "c053783bf1226890bcbe4bd3071daae12fa13add901513f638059340922b2c65", "In (a, ?a), ? wrongly precedes the second sequence particle Name a instead of following it."),
    ("48", "n07", "aff055d564a25e79025b52221bf7f05eb6ea6266eda8dd2c04c991020e9f343a", "In ( a^ | a ), a itself is a legal Name and a complete [48] cp with no suffix. The attempted a^ branch cannot be consumed as a particle: ^ is neither a Name character nor a permitted occurrence suffix, and is illegal at the surrounding [49] group boundary before |. This does not assert that the legal prefix a violates [48]."),
    ("47", "v01", "14695cccd92e8782a0565c9ac176c9e31209ceca90609878659478eabc38d205", "The child0 through child8 declarations, including child5_1, lexically exercise [47] children, [48] cp, [49] choice and [50] seq. child0 (a) is a singleton seq, not a choice. child1 (a|b|c) is choice. child2 (a,b,b?,a*,c,c,a,a,b+,c) scopes ?, * and + to individual Names. child3 (a+|b)? scopes + to a and ? to the outer choice. child4 (a,(b|c)+,(a|d)?,(e|f)*)? scopes suffixes to nested choices and ? to the outer seq. child5 ((a,b)|c?|((d|e),b,c))* has an outer repeated choice, optional Name c and a nested choice inside a seq. child5_1 ((a,b)*|(c,b)?|(d,a)+|((e|f),b,c))* separately scopes *, ? and + to sequence particles inside an outer * choice. child6 (a,b,c)* repeats the whole seq. child7 ((a,b)|c*|((d|e),b,c))+ scopes * to c and + to the outer choice. child8 (a,(b|c),(a|b),b)+ repeats the outer seq with nested choices. Actual instance content is root containing a and b; b contains c and character data. None of the child declarations, nor d/e/f, is instantiated. These are lexical examples, not a claim that all declared models are deterministic or validated."),
):
    category = 'valid' if suffix == 'v01' else 'not-wf'
    case_id = f'ibm-{category}-P{production}-ibm{production}{suffix}.xml'
    uri = f'{category}/P{production}/ibm{production}{suffix}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'none', 'SECTIONS': '3.2.1'}
    if category == 'valid':
        attrs['OUTPUT'] = 'valid/P47/out/ibm47v01.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-satisfied' if category == 'valid' else 'production-violated',
        'Rationale': rationale + ' Static original-byte relevance only; no parser, validation, output comparison or runtime credit. Malformed aElement declarations remain errors even though unused by the root instance.'
                     if category == 'not-wf' else rationale + ' Static lexical review only; no parser, validation, output comparison or runtime credit.'
    }
    if category == 'valid':
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'production', 'Key': key, 'Expectation': 'production-satisfied',
            'Rationale': rationale + ' Lexical declaration evidence only, not instance coverage or a determinism/validity verdict.'
        } for key in ('48', '49', '50')]
    elif (production, suffix) == ('47', 'n06'):
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'production', 'Key': '50', 'Expectation': 'production-satisfied',
            'Rationale': 'The (a,a) sequence is complete before the invalid ^ suffix.'
        }]
    elif (production, suffix) == ('48', 'n07'):
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'production', 'Key': '49', 'Expectation': 'production-violated',
            'Rationale': 'After the legal particle a, the enclosing choice cannot consume ^ before |.'
        }]


# Original P52/P53: declaration envelopes and attribute definitions are distinct.
for production, suffix, sha, rationale in (
    ('52', 'n01', '587a550f62cdadbc12214c8394435f313d3d1fba0c8081dec89e803bdd5ac476', 'attr1 is a legal element Name; CDATA can then be the attribute Name, but #IMPLIED cannot be AttType. The comment claiming a missing Name is not a literal parse.'),
    ('52', 'n02', '29bee7377f44070b6b5091d7cc007fae675c0669b35c10e70e2500493596ddc9', '<!ATTLISTa lacks the required S after the exact <!ATTLIST keyword.'),
    ('52', 'n03', '3285e5cdbd0990d22cc7d14c07f945a44278a8b90d63572b173e9494ccf41106', 'attr1 is a legal element Name; CDATA can be the attribute Name, but "defaultAttValue" cannot be AttType. The later a attr2 does not repair this.'),
    ('52', 'n04', 'd3e160e6ec01a67b6cbf3268b15ef4301a8d1c8be3ab11c68e14fc68e9178177', '<!Attlist uses the wrong case for the literal <!ATTLIST keyword.'),
    ('52', 'n05', '2767ca1b2863c0c9ce3b78e347905414d4eebb9458879302fa59317ae573dbbc', 'After element Name a, zero AttDef occurrences are legal, but <!--* random *--> starts where the declaration needs > (or an AttDef starting with S Name). The comment terminator is not the missing declaration close.'),
    ('52', 'n06', '4568d89403f008e77e6ffb65b85ef9db582a5cb3394e742fe24b28fa5144896a', '<ATTLIST lacks ! in the required <!ATTLIST opener.'),
    ('53', 'n01', '4732413c82ae910a0f42209fe75b33476b37288e0d4cf71af3880120143c4557', 'After attr1 CDATA and S, > cannot supply the required DefaultDecl.'),
    ('53', 'n02', '2606991ba7561d986dd8fbfd7ada471fd072f6ec012d2652d76e2064373250f9', 'attr1 (abc|def)"def" lacks S between the enumeration AttType and quoted DefaultDecl.'),
    ('53', 'n03', '005c26dc764104cd2c7cc692e262d2619a0b4683f370a453b67693625be78e32', 'In attr1 #IMPLIED, #IMPLIED cannot supply AttType; a default keyword does not replace the missing type.'),
    ('53', 'n04', '8553f911feffc5305c008acae0a0178e8232850cd93834c585660dee812de611', 'attr1(abc|def) lacks S between attribute Name attr1 and enumeration AttType.'),
    ('53', 'n05', '88ead246c5dc26b7304f8c83c9640c256dfd8d31c85c3fbc45e009ad9dacaad1', 'After element Name a and S, (abc|def) cannot begin the required attribute Name.'),
    ('53', 'n06', 'dc920555f62bc6453b430915be3a04d2c25ec158807a8a912fc628b5070d6802', 'The first AttDef, attr1 CDATA "default", is valid. The second lacks its initial S before attr2; independently, lowercase #required is not a DefaultDecl keyword. No validation or diagnostic sequence is required or inferred.'),
    ('53', 'n07', 'd542578d264908c89dbbbac791c720d669d7724e5ac3a223b01fa699bd59ef61', 'After element Name a and S, (abc|def) precedes attr1 but cannot begin the required attribute Name.'),
    ('53', 'n08', '04198b180863ce3c40bd398f86d682013725c41e4c4858d54836aa03b5c7bd54', 'After element Name a and S, "default" cannot begin the required attribute Name; later CDATA attr1 cannot reorder the grammar.'),
    ('52', 'v01', '869ea43ceb9494e7ec286eeb3abbabf64fffdb2de926ea341bc9f96f126faf91', 'Both <!ATTLIST a> and <!ATTLIST a > legally have zero AttDef occurrences. The two b declarations contain valid AttDef occurrences: battr1 CDATA #REQUIRED; battr2 CDATA #IMPLIED; battr3 CDATA #FIXED "fixedvalue"; battr4 (abc|def) "abc". The instance explicitly supplies battr1="anyvalue", battr3="fixedvalue", and battr4="def" (not the omitted-attribute default abc); implied battr2 is absent. Actual historical OUTPUT has those same three attributes and no battr2 (131 bytes, SHA-256 f886dbeaa74bc99ba3dea784ceb335754f99a006a623fee8cb6bb531240d807f).'),
):
    category = 'valid' if suffix == 'v01' else 'not-wf'
    uri = f'{category}/P{production}/ibm{production}{suffix}.xml'
    case_id = f'ibm-{category}-P{production}-ibm{production}{suffix}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'none', 'SECTIONS': '3.3'}
    if category == 'valid':
        attrs['OUTPUT'] = 'valid/P52/out/ibm52v01.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-satisfied' if category == 'valid' else 'production-violated',
        'Rationale': rationale + ' Static original-byte syntax review only, not a named WFC/VC or parser, validation, diagnostic-order or output-comparison verdict.'
    }
    if production == '53' or suffix in ('n01', 'n03', 'v01'):
        related = '52' if production == '53' else '53'
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'production', 'Key': related,
            'Expectation': 'production-satisfied' if category == 'valid' else 'production-violated',
            'Rationale': rationale + ' [52] requires complete [53] occurrences within its declaration envelope; this scoped link concerns that exact definition syntax only, not a named constraint or runtime outcome.'
        }]

# Original P49/P50: expanded grammar is distinct from group/PE nesting validity.
for production, suffix, sha, rationale in (
    ('49', 'n01', 'ac31966c9c1cfd4b7e1617050b6931e092df5b87916e3845cafd6addad0f5758', '(|)* lacks both required particles.'),
    ('49', 'n02', '8ecc0248a3df648100288674309badde114cb2791cb15ed795cfb8249122cc74', '(a |b|)* lacks a particle after the final |.'),
    ('49', 'n03', '0563f5aa16bd810bd3e42eb734b4f274b62809ae8fbfb98f43c02f12b9eaa1a2', '(a!b)+ uses ! instead of |.'),
    ('49', 'n04', '16090443306a338928d5f16e59732cc04ad13125fbcf7265ed954520978df6e1', '(a b) lacks the separator between particles; S is not a separator.'),
    ('49', 'n05', '10bd456e22b3737132f705a737c5bf428d72a9a31da77c069e307a24e86af24d', '(a ||b)* lacks a particle between the two separators.'),
    ('49', 'n06', '289a732f838904c1a12277ea7311c150a635519ae6c4a93744e27820ad0f60ee', '(a |b * lacks the closing ) AND has S between b and *, so * cannot be the adjacent occurrence suffix of b. These are distinct defects.'),
    ('50', 'n01', 'cb83b82b2e31ab1473139b43e7a96d4bf3efb3b89ce7009ac58d6ca5a1b485c5', '(,) lacks both particles.'),
    ('50', 'n02', '5e9aba31d9ac92b456c8a027526ab0e11fd16588dcca53b9b54d7c5c4156ee10', '(a,a,)+ lacks a particle after the last comma.'),
    ('50', 'n03', '10d961939c2f82597cb96e2dbaca95f3e4e72c6345049b5678c95b9304d7e73f', '(a,a|b) mixes comma and | at the same group level; it matches neither seq nor choice. Nested choices would be legal, but no nested group is present.'),
    ('50', 'n04', '866cb5f7965fd8adfc36b2dde4a69e579bafa87e04e3ba7e7d2d7283051f7abe', '(a . b)* uses . instead of a comma separator.'),
    ('50', 'n05', 'd61395a9b848dc16f9a2ec43a2136647105d602b347bd634c20a3efbe6e58be4', '((a|b),,a)? has a valid nested choice (a|b), but lacks a particle between the two commas.'),
    ('50', 'n06', '318301b21fccfede7528fcea310bf3a68e1cc232c33b888c0fec2fe15356f40f', '((a|b) (b|a)) has two valid nested choices, but lacks their separating comma; whitespace does not repair the outer seq.'),
    ('50', 'n07', '4c223e298656296d83bfcf39cca1add798e876e854692673199986d11c6db43e', '(a, b]* closes with ] rather than ).'),
    ('49', 'i01', '661c2dbd6832dc4af639b95173619b7e9588bf0e82520f1cc3e8b2dcf8c4aa59', 'child1 expands to " (a|b  |c) ": a legal choice after PE padding, but its opening parenthesis belongs to choice1 and its closing parenthesis to choice2. child1 is not instantiated; root contains a then b, and b contains c and text.'),
    ('49', 'v01', 'dc00e46a50491c58a3e62524319411bffc59c551f85ba9bb95a6324c15b36d30', 'child1 expands to "(a , (a|b|c) ,c )", a seq containing a choice wholly supplied by choice1. child2 expands to "( a|b |c)", a choice whose parentheses are both literal: choice2 supplies no parentheses. Neither child1 nor child2 is instantiated; root contains a then b, and b contains c and text.'),
    ('50', 'i01', 'cf2e2709054a6d570e869eba777d645f3079a0bd8748b629be35bae53e87d030', 'child1 expands to "( (a,b,c )|c)", a legal outer choice with an inner seq after PE padding. The inner opening parenthesis is in choice1 but its closing parenthesis is literal; the outer parentheses are literal. child1 is unused; root contains a then b, and b contains c and text.'),
    ('50', 'v01', 'e762921735235652c4bedb5b304ef9c722409cc0d62987df211181db5cb4790f', 'child1 expands to " (a,b,c) ", a seq wholly supplied by seq1. child2 expands to "( a,b ,c)", a seq with both parentheses literal and no parentheses in seq2. Both are instantiated under separate c elements inside b, each with a,b,c children in that order; root contains a then b, and b also has text.'),
):
    category = {'n': 'not-wf', 'i': 'invalid', 'v': 'valid'}[suffix[0]]
    stem = f'ibm{production}{suffix}'
    uri = f'{category}/P{production}/{stem}.xml'
    case_id = f'ibm-{category}-P{production}-{stem}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'none' if category == 'not-wf' else 'parameter', 'SECTIONS': '3.2.1'}
    if category != 'not-wf':
        attrs['OUTPUT'] = f'{category}/P{production}/out/{stem}.xml'
    pin = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-violated' if category == 'not-wf' else 'production-satisfied',
        'Rationale': rationale + ' Static original-byte grammar review only; no parser, validation, retrieval, output comparison or execution credit.'
    }
    if category == 'not-wf':
        pin['Rationale'] += ' The malformed aElement declaration is unused, but still a syntax error.'
    else:
        length, companion_sha = {
            ('49', 'i01'): (241, 'c901bd03f969cde24ceb93e67bea2cc78fba62d21ff6d345d3b818efc4c70f6a'),
            ('49', 'v01'): (334, '1495b552019fef9f24c1d998d2f491f4e5193ef2a811960485f0b29b2f8db07e'),
            ('50', 'i01'): (194, '51283b40322018cc6e976de4ac8f16e6371b2ddf4e6de72339e3d2c4d79f9b2d'),
            ('50', 'v01'): (315, '2870d0ffbbba001f8cde59be9591c98ffa0cd76ef6792461531b6203363c3c41'),
        }[production, suffix]
        pin['RequiredCompanions'] = [{'Member': 'xmlconf/ibm/' + uri[:-3] + 'dtd',
                                      'Sha256': companion_sha, 'Bytes': length}]
        pin['AdditionalRules'] = [{
            'Kind': 'VC', 'Key': 'vc-PEinGroup',
            'Expectation': 'constraint-violated' if category == 'invalid' else 'constraint-satisfied',
            'Rationale': rationale + ' Proper Group/PE Nesting is validation-only, independent of expanded syntax and instance use; no validating result is claimed.'
        }]
        if production == '50' and suffix == 'i01':
            pin['AdditionalRules'].append({
                'Kind': 'production', 'Key': '49', 'Expectation': 'production-satisfied',
                'Rationale': 'The expanded outer choice ( (a,b,c )|c) is lexically legal despite the separate group/PE nesting VC violation.'
            })
    CURATED_PRODUCTIONS[case_id] = pin


# IBM P28–P31 originals: local DTD grammar is separate from validity and PE placement.
for attrs, sha, rationale in (
    ({"URI":"not-wf/P28/ibm28n01.xml","TYPE":"not-wf","ID":"ibm-not-wf-P28-ibm28n01.xml","ENTITIES":"none","SECTIONS":"2.8"},
     '81097357c0435ede13d00a5b4d4f055305ecf8a6f4e7bf287745c0da765cc08a',
     "SYSTEM can lexically be Name, but the following quoted literal cannot be ExternalID without its keyword; the intended root Name is missing. The stray literal names an archive file but does not establish an external subset."),
    ({"URI":"not-wf/P28/ibm28n02.xml","TYPE":"not-wf","ID":"ibm-not-wf-P28-ibm28n02.xml","ENTITIES":"none","SECTIONS":"2.8"},
     '4907a0538938d3f604977d70229f284a67b772e6b2d3f90751015725160123b1',
     "The internal subset precedes the required Name, and animal appears after ]; [28] permits only S? then > there."),
    ({"URI":"not-wf/P28/ibm28n03.xml","TYPE":"not-wf","ID":"ibm-not-wf-P28-ibm28n03.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'e54ef85b3504b17c8e76f241ef4b5890d51313cb9fa6dfb14db8af445419983a',
     "ExternalID and root Name are reversed. Taking SYSTEM as Name leaves an illegal quoted literal; the later animal cannot repair it. The stray literal is not a bound external identifier."),
    ({"URI":"not-wf/P28/ibm28n04.xml","TYPE":"not-wf","ID":"ibm-not-wf-P28-ibm28n04.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'fb617999951b61cba1026f93b7f6c370caa6b5a6b31e513818506babbcd4afd8',
     "aniaml is a legal Name, but &generalE; is neither markupdecl nor DeclSep in intSubset [28b]; the tail ] animal> also violates [28]. In the instance &generalE lacks its semicolon, independently violating [68]. The mismatched aniaml/animal names concern the separate root-type VC, not lexical Name syntax. The standalone %parameterE; between declarations is legal [28a]/[69]."),
    ({"URI":"not-wf/P28/ibm28n05.xml","TYPE":"not-wf","ID":"ibm-not-wf-P28-ibm28n05.xml","ENTITIES":"none","SECTIONS":"2.8"},
     '969c6162d81f430648981c15c8d198b8c572825b6ada6b123f2096b33198dea7',
     "<!DOCtYPE has wrong case for the exact <!DOCTYPE keyword."),
    ({"URI":"not-wf/P28/ibm28n06.xml","TYPE":"not-wf","ID":"ibm-not-wf-P28-ibm28n06.xml","ENTITIES":"none","SECTIONS":"2.8"},
     '4f61c994f15f1ba54a1eb3a3a9a8fbab441c4df3489ca6160a10da2645924aad',
     "The internal subset lacks closing ] before >."),
    ({"URI":"not-wf/P28/ibm28n07.xml","TYPE":"not-wf","ID":"ibm-not-wf-P28-ibm28n07.xml","ENTITIES":"none","SECTIONS":"2.8"},
     '1015d522bdaec2d449f189f691b6a62040eb11d7c1b7dea2ee61519d78fcb61e',
     "The opening { cannot replace the required [."),
    ({"URI":"not-wf/P28/ibm28n08.xml","TYPE":"not-wf","ID":"ibm-not-wf-P28-ibm28n08.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'e65d8c100fa12b44bfbc94484da69754a90261e623b2b7634f658c7784566e76',
     "<?DOCTYPE is PI-like, not <!DOCTYPE. It also lacks the PI terminator ?>; ]> does not close a PI."),
    ({"URI":"not-wf/P29/ibm29n01.xml","TYPE":"not-wf","ID":"ibm-not-wf-P29-ibm29n01.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'f5ce59090f348c42984829c72e3ee59f981decd8b53a6d59653b82f311c292b9',
     "An XMLDecl-shaped <?xml version=\"1.0\" encoding=\"ASCII\" ?> occurs inside the internal DTD, not at document start. It is not a [29] alternative: xml is forbidden as PITarget, and XMLDecl is not markupdecl."),
    ({"URI":"not-wf/P29/ibm29n02.xml","TYPE":"not-wf","ID":"ibm-not-wf-P29-ibm29n02.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'e9bec7d7c9fe02460c2471e3f846ee91faa225a41a12c4366f4cf43f089c8c3b',
     "%parameterE; occurs within internal elementdecl, attempting to supply leopard EMPTY>. Its [69] spelling is legal but placement violates PEs in Internal Subset."),
    ({"URI":"not-wf/P29/ibm29n03.xml","TYPE":"not-wf","ID":"ibm-not-wf-P29-ibm29n03.xml","ENTITIES":"none","SECTIONS":"2.8"},
     '93eb6e24b5edf58a8abd219f809182a71784980579534b34241cf6b27767bf99',
     "%parameterE; occurs within internal AttlistDecl, attempting to supply attribute Name color. Its [69] spelling is legal but placement violates PEs in Internal Subset."),
    ({"URI":"not-wf/P29/ibm29n04.xml","TYPE":"not-wf","ID":"ibm-not-wf-P29-ibm29n04.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'ab15d9448735e942e75141d97cd2df96104112e971cc1358fd4bf1c545e4f061',
     "%parameterE; occurs in the EntityValue of an internal general entity declaration. The EntityDecl matches the [29] grammar because EntityValue permits [69]; it is the separate PEs in Internal Subset constraint that forbids the reference at that position."),
    ({"URI":"not-wf/P29/ibm29n05.xml","TYPE":"not-wf","ID":"ibm-not-wf-P29-ibm29n05.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'b070cba8444375892e6ccf7886b57f59a1797ea278fb83178a0470e35b304b37',
     "The attempted PI <?music %parameterE; has no ?> terminator. PE references are not recognized inside PI data: the replacement text ending ?> cannot close it. Literal %parameterE; has [69] shape, not an actual expanded reference here; do not infer a placement-WFC violation from the catalog comment."),
    ({"URI":"not-wf/P29/ibm29n06.xml","TYPE":"not-wf","ID":"ibm-not-wf-P29-ibm29n06.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'b0c6d91cedb41fb12712f66f845dce9d11e7a223d08094a678f804037851af08',
     "The comment <!-- This is %parameterE; has no --> terminator. PE references are not recognized inside comments: replacement text ending --> cannot close it. Literal %parameterE; has [69] shape only; do not infer an actual PE expansion or placement-WFC violation."),
    ({"URI":"not-wf/P29/ibm29n07.xml","TYPE":"not-wf","ID":"ibm-not-wf-P29-ibm29n07.xml","ENTITIES":"none","SECTIONS":"2.8"},
     'ae95c779a94d31fe6357eb30f2aa3b39aff4fc9ed03391b3b18c41140e3532e5',
     "%parameterE; occurs inside internal NotationDecl, attempting to supply cat SYSTEM. Its [69] spelling is legal but placement violates PEs in Internal Subset. cat.txt is a notation identifier, not a required entity."),
    ({"URI":"not-wf/P30/ibm30n01.xml","TYPE":"not-wf","ID":"ibm-not-wf-P30-ibm30n01.xml","ENTITIES":"parameter","SECTIONS":"2.8"},
     '2d5e0b311f7617dcd21f8b99a35c9ac2d52b1338027ccaa16c55310c768dfa1f',
     "The external subset starts with animal EMPTY and then an XML TextDecl-shaped sequence. [30] permits TextDecl only at the beginning; the later <?xml ...?> cannot be [29] PI because xml is reserved. The leading elementdecl alone satisfies [29], not the complete external subset."),
    ({"URI":"not-wf/P31/ibm31n01.xml","TYPE":"not-wf","ID":"ibm-not-wf-P31-ibm31n01.xml","ENTITIES":"parameter","SECTIONS":"2.8"},
     'f6a278c3e4a1fd9cd92f3e8f264f649ff8f5715089295d48fdab3890d36be9e3',
     "The external subset begins with a legal TextDecl, then legal animal EMPTY and generalE declarations. The standalone &generalE; in the external subset refers to the declared internal general entity, but is not markupdecl, conditionalSect or DeclSep; [31] forbids it here. A general reference cannot be substituted for a [28a] parameter reference."),
    ({"URI":"invalid/P28/ibm28i01.xml","TYPE":"invalid","ID":"ibm-invalid-P28-ibm28i01.xml","ENTITIES":"none","SECTIONS":"2.8","OUTPUT":"invalid/P28/out/ibm28i01.xml"},
     'e3146fdf2852bb3f12714f0903242f5594ce26f28fdf7cfbfb5551472872aaaf',
     "The complete <!DOCTYPE tiger [<!ELEMENT tiger EMPTY>]> satisfies local [28] syntax. The instance root is animal, not tiger, violating the separate Root Element Type VC; animal is also undeclared, independently violating Element Valid. Historical OUTPUT is <animal></animal>, not validation evidence."),
    ({"URI":"valid/P28/ibm28v01.xml","TYPE":"valid","ID":"ibm-valid-P28-ibm28v01.xml","ENTITIES":"none","SECTIONS":"2.8","OUTPUT":"valid/P28/out/ibm28v01.xml"},
     'ed81c494e675f0cd896edf22c96e450b7256ebacf65c92c9863f58f9bf0f10c5',
     "The internal animal EMPTY declaration and <!DOCTYPE animal [...]> satisfy [28]. The instance is <animal/>; historical OUTPUT is <animal></animal>."),
    ({"URI":"valid/P28/ibm28v02.xml","TYPE":"valid","ID":"ibm-valid-P28-ibm28v02.xml","ENTITIES":"parameter","SECTIONS":"2.8","OUTPUT":"valid/P28/out/ibm28v02.xml"},
     '96a1dcb9d403687083b81c970521475b14cfb4f7ac0d0dcb8921836f15165d86',
     "DOCTYPE combines SYSTEM ibm28v02.dtd with an internal subset. The companion declares animal (cat|tiger|leopard)+. Internal PE references between declarations supply leopard, small, big and the tiger ATTLIST; forcat is an internal general entity used in content. The notation system literal ibm28v02.txt is not an entity dependency. Historical OUTPUT retains the sound PI and notation, expands forcat and spells empty tags explicitly."),
    ({"URI":"valid/P29/ibm29v01.xml","TYPE":"valid","ID":"ibm-valid-P29-ibm29v01.xml","ENTITIES":"none","SECTIONS":"2.8","OUTPUT":"valid/P29/out/ibm29v01.xml"},
     '417a596e70993bc47a427a9104345b4ab2c4ee08ae4710a850a00b2e404f36a4',
     "The internal subset contains all six [29] alternatives: elementdecl, AttlistDecl, EntityDecl, NotationDecl, PI and Comment. Whitespace is [28a], not [29]. forcat is internal and used in cat content. The notation ibm29v01.txt is not an external entity. Historical OUTPUT retains sound PI/notation, expands forcat and omits comments."),
    ({"URI":"valid/P29/ibm29v02.xml","TYPE":"valid","ID":"ibm-valid-P29-ibm29v02.xml","ENTITIES":"parameter","SECTIONS":"2.8","OUTPUT":"valid/P29/out/ibm29v02.xml"},
     '11ecc2b067a3eb616d310df8692f420aa0316198f797faffa3179f616b27191a',
     "The internal subset contains all six [29] alternatives. %make_leopard_element; occurs between declarations as [28a]/[69], supplying a complete leopard declaration, not as a [29] alternative itself. forcat is an internal general entity actually used in cat content. Despite ENTITIES=parameter, there is no external entity declaration, external subset or entity companion; ibm29v01.txt is only a notation identifier. Historical OUTPUT retains sound PI/notation and expands forcat."),
    ({"URI":"valid/P30/ibm30v01.xml","TYPE":"valid","ID":"ibm-valid-P30-ibm30v01.xml","ENTITIES":"parameter","SECTIONS":"2.8","OUTPUT":"valid/P30/out/ibm30v01.xml"},
     'ace3c09d10a6a92f56325e061a0da2cb68cb98923b5b4697481234ffed2e16f5',
     "The external subset contains only <!ELEMENT animal EMPTY> and whitespace: [30] permits TextDecl to be absent. The declaration is [29]; whitespace is [28a] within [31]. Historical OUTPUT is <animal></animal>."),
    ({"URI":"valid/P30/ibm30v02.xml","TYPE":"valid","ID":"ibm-valid-P30-ibm30v02.xml","ENTITIES":"parameter","SECTIONS":"2.8","OUTPUT":"valid/P30/out/ibm30v02.xml"},
     '29a291a8419c59c6c9a1dd7718ec8432021c4566ef9425381a5c6b5aa234473c',
     "The external subset starts with a [77] TextDecl including required encoding, followed by animal EMPTY and whitespace. [30] permits this order. TextDecl is not [29]; the element declaration is [29], whitespace [28a]. Historical OUTPUT is <animal></animal>."),
    ({"URI":"valid/P31/ibm31v01.xml","TYPE":"valid","ID":"ibm-valid-P31-ibm31v01.xml","ENTITIES":"parameter","SECTIONS":"2.8","OUTPUT":"valid/P31/out/ibm31v01.xml"},
     '240b01ef6088e5c88830f87aac47b842871e5d0c10d14ceb8c737319d6ac2f2d',
     "After the initial TextDecl, the external subset uses INCLUDE to declare rootElement, then %rootElement; to supply animal ANY; a comment and make_tiger_element declaration/reference supply tiger EMPTY. IGNORE contains an inactive animal EMPTY declaration. Thus [31] combines conditionalSect, markupdecl and DeclSep; standalone PE references and whitespace are [28a], not [29]. TextDecl belongs to [30], not [31]. Historical OUTPUT contains animal with tiger explicitly closed."),
):
    production = attrs['URI'].split('/')[1][1:]
    case_id = attrs['ID']
    pin = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f"xmlconf/ibm/ibm_oasis_{attrs['TYPE']}.xml",
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': ('production-violated' if attrs['TYPE'] == 'not-wf' and
                        case_id != 'ibm-not-wf-P29-ibm29n04.xml' else 'production-satisfied'),
        'RequiredCompanions': [],
        'Rationale': rationale + ' Static original-byte relevance only; no parser, validation, diagnostics, retrieval, output comparison or runtime credit.'
    }
    companion = {
        'ibm-valid-P28-ibm28v02.xml': ('valid/P28/ibm28v02.dtd', 40, '35d9929e420b86abdf5091535ba8b1ac4916810451d93ba23f6fd80961d3849b'),
        'ibm-not-wf-P30-ibm30n01.xml': ('not-wf/P30/ibm30n01.dtd', 129, '791bdef395c990962b57dd6fdfd933469d837359da40addc6279a884d85af6f2'),
        'ibm-valid-P30-ibm30v01.xml': ('valid/P30/ibm30v01.dtd', 25, 'fe34d07374dd5e75c049a9bbd2a88ec05e14dbfcdecfbb2d1a6f27803f7a0749'),
        'ibm-valid-P30-ibm30v02.xml': ('valid/P30/ibm30v02.dtd', 65, '7645697b8e023e19c7a4bd1276a6e87eb483706ab16dc86bccaa6628bd3edf04'),
        'ibm-not-wf-P31-ibm31n01.xml': ('not-wf/P31/ibm31n01.dtd', 167, '3922a58d76c8d1815409721f99f004816cbdf91dda606e388af8068cee65d06e'),
        'ibm-valid-P31-ibm31v01.xml': ('valid/P31/ibm31v01.dtd', 286, '7f206226ac397e3e04de2a60bc1f15a9c9919cecce56568887d895829848aea6'),
    }.get(case_id)
    if companion:
        member, size, companion_sha = companion
        pin['RequiredCompanions'] = [{'Member': 'xmlconf/ibm/' + member,
                                      'Bytes': size, 'Sha256': companion_sha}]
    extra = []
    if case_id == 'ibm-invalid-P28-ibm28i01.xml':
        extra = [('VC', 'vc-roottype', 'constraint-violated'),
                 ('VC', 'elementvalid', 'constraint-violated')]
    elif production == '29' and attrs['TYPE'] == 'not-wf' and attrs['URI'][-7:-4] in ('n02', 'n03', 'n04', 'n07'):
        extra = [('WFC', 'wfc-PEinInternalSubset', 'constraint-violated'),
                 ('production', '69', 'production-satisfied')]
    elif production == '29' and attrs['URI'].endswith(('ibm29n05.xml', 'ibm29n06.xml')):
        extra = [('production', '16' if attrs['URI'].endswith('ibm29n05.xml') else '15', 'production-violated')]
    elif production == '30':
        extra = [('production', '31', pin['Expectation'])]
    elif production == '31':
        extra = [('production', '30', pin['Expectation'])]
    if attrs['TYPE'] == 'valid' and (production in ('30', '31') or
                                     attrs['URI'].endswith(('ibm28v02.xml', 'ibm29v02.xml'))):
        extra.append(('production', '28a', 'production-satisfied'))
    if attrs['TYPE'] == 'valid' and production == '31':
        extra.append(('production', '29', 'production-satisfied'))
    pin['AdditionalRules'] = [
        {'Kind': kind, 'Key': key, 'Expectation': expectation, 'Rationale': rationale}
        for kind, key, expectation in extra]
    CURATED_PRODUCTIONS[case_id] = pin

# First-binding originals: grammar links do not encode section 3.3/4.2 semantics.
for category, suffix, key, sha, rationale, companion in (
    ('sa', '045', '52', '7cc456d94bed060c113c3cbbbf58576bcbcc059e9a499cddef1b4c758408d86d',
     'Both declarations match [52] AttlistDecl. Separately, section 3.3 makes the first a1 default v1 binding, ignoring z1; OUTPUT has a1="v1". Raw SECTIONS already cites [52] exactly: this is curated corroboration, not new raw evidence.', None),
    ('sa', '086', '71', 'f79c6f1553618062792b3f0f4e994cb47bae2c979e01c0160c37e1b91f010b85',
     'Both internal general entity declarations match [71] GEDecl; the second quoted EntityValue "<foo>" is lexically legal. Separately, section 4.2 binds e to the first, empty replacement text, so the later unbalanced text is not expanded; OUTPUT is <doc></doc>.', None),
    ('not-sa', '006', '52', '40f26147e91aefc1c3a08bec1c34826bb109e8371b1e6f0c38159446bb9d31eb',
     'Internal and external declarations match [52] AttlistDecl. Section 2.8 considers the internal subset first, and section 3.3 binds each attribute on its first definition: a1=v1 beats external w1, while external a2=w2 remains; OUTPUT contains both. Raw [52] is already exact; curated corroboration adds no raw citation.', (66, 'd1f65cf046b0b16c192c8d03702c056d787f2bf4854fa244190cdb0403f718a4')),
    ('not-sa', '010', '52', 'd479a3e196516eb848d71d86ee0cb7b33314f7c1781cc904f7cc6c27a5837ac7',
     'Both declarations match [52] AttlistDecl. Section 3.3 gives internal a1=v1 priority over external v2; OUTPUT has v1. Raw [52] is already exact; this curated link corroborates it rather than adding raw evidence.', (56, 'fb16517ede1980858afdab438156b07761ef8c8438b6f7df5fb61d7804769f58')),
    ('not-sa', '025', '72', 'a30de5e6829b9e8fb51936d14ac9150fb595585b1d67f95f57272f90f24b12d3',
     'The external subset contains internal parameter entity declarations matching [72] PEDecl: e="x", then e="y", then v containing quoted %e;. These are not external PE declarations. Section 4.2 binds e to x first; expansion in v produces a quoted x default, and %v; supplies it to ATTLIST. OUTPUT has a1="x".', (112, 'af647d960a92aeb75906108eb856018852adce9c757682f554520f93e17af8ea')),
    ('not-sa', '026', '52', '5fedfc15e93564892261da353347ed57bc608f029f9a2e0db401ca9260cc7417',
     'The companion and local ATTLIST match [52] AttlistDecl. The internal subset declares external PE e, then references %e; BEFORE the local ATTLIST: companion a1=w1 is encountered first, so section 3.3 ignores local a1=x1 but keeps a2=x2. OUTPUT has w1 and x2; internal-subset location alone does not give the later declaration priority. Raw [52] is already exact; this is curated corroboration.', (30, 'c8d780d44b86d55f8e82023a00ddea5cbbbc96e9b4c56b45b6ac4a14af5f7a48')),
):
    case_id = f'valid-{category}-{suffix}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': f'xmlconf/xmltest/valid/{category}/{suffix}.xml',
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': 'valid', 'ENTITIES': 'none' if category == 'sa' else 'both',
                              'ID': case_id, 'URI': f'valid/{category}/{suffix}.xml',
                              'SECTIONS': '4.2' if key in {'71', '72'} else '3.3 [52]',
                              'OUTPUT': f'valid/{category}/out/{suffix}.xml'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': 'production-satisfied',
        'Rationale': rationale + ' This separates lexical satisfaction from first-binding semantics; it is not a parser execution verdict.' +
                     (' Nonvalidating processors may omit external subset/PE processing; reviewed companion and OUTPUT bytes do not prove actual retrieval.' if companion else ''),
        **({'RequiredCompanions': [{'Member': f'xmlconf/xmltest/valid/not-sa/{suffix}.ent',
                                    'Bytes': companion[0], 'Sha256': companion[1]}]}
           if companion else {})
    }


# External-subset conditional sections: actual keywords, not historical citations.
for category, suffix, sections, sha, size, companion_sha, key, rationale in (
    ("not-wf", "001", "3.4 [62]",
     "b5112e4143639fcb62e75a14686d2b0db3cffcbdd92c64666ad8e2d4032ad661", 45,
     "611a7402c45b31b0bf81cf03f80ae6e8e1e0cb484488e0869755e9458ac06bd7", "62",
     "Literal INCLUDE opens a section but the physical closing bytes are ]> instead of required ]]>, violating [62]."),
    ("not-wf", "003", "3.4 [62]",
     "19ae73f88dce9ad1a74fe10c685e43d5dcc3c6ed4c165d73e0c290a18eab7929", 40,
     "4a065297be981bd380418bd7a4f48e914f5b5ffbda3f77b6083f5a6698110b6d", "63",
     "Literal IGNORE opens a section and reaches EOF without ]]>, violating [63]. Raw SECTIONS [62] is retained verbatim, not the actual keyword grammar."),
    ("not-wf", "004", "3.4 [62]",
     "635bc6b7fa6c53c0fbde687fd35ac5bd9845dc96a905b81d4d113deacc28fb49", 41,
     "c82dfa6928b69d03645de6a0387f753e6eba9a88d85ff270b4980c7e7ac73f2c", "62",
     "Literal INCLUDE opens a section and reaches EOF without ]]>, violating [62]."),
    ("not-wf", "006", "3.4 [62]",
     "9d1c3a8b30cd41f5727819366c7f9c6ffa1bc0e6c92e1d7fac1200f97511dd88", 43,
     "fabb23ce739661f3761489a5101ba34dae11b9bd9a8df24c3cc7e4330527206c", "62",
     "Literal INCLUDE is followed by CRLF then <!ELEMENT: the required opening [ after INCLUDE is missing, despite a later ]]>. This violates [62], not an absent closing delimiter."),
    ("valid", "013", "3.4 [62]",
     "a9d463fd81e3789f58d7346cc5a99d12f8dffd0846fbe134090c5fe358b80e09", 76,
     "ee1876d2522600510fab7f3683e5c1cb1d16a1a15de5e3de72de9bc8b66fd98b", "62",
     "Literal spaced INCLUDE includes the a1 CDATA v1 declaration; historical OUTPUT has a1=\"v1\"."),
    ("valid", "014", "3.4 [62]",
     "f952de508d3f7f0c31680828b5d9573d9360b2b24eb7929895970ae3ef536638", 72,
     "64a71d75804caf6205d2f1a0bdfc514714d9ed3e07a5621799d0974085a3a91c", "62",
     "Internal PE e supplies INCLUDE in the external subset keyword position; the included a1 CDATA v1 declaration appears in historical OUTPUT as a1=\"v1\"."),
    ("valid", "015", "3.4 [63]",
     "8b08e3f1cc4084cd5c72f66db64e19698f06d22b9560e23be28a1a2325e49eb4", 102,
     "581efa0da2ee6ab812e92b2905c3084418db207033a987682dbe58e19f600f4c", "63",
     "Internal PE e supplies IGNORE in the keyword position; the apparent a1 default declaration inside is ignored, while the following a2 CDATA v2 declaration is included. Historical OUTPUT has only a2=\"v2\"."),
    ("valid", "016", "3.4 [62]",
     "4f00a2c7c4f7b6398544494596b00218b17f5b34fe9ab1a228925237a99eb2a8", 70,
     "011c2c06b222683e1ca89b136598fccd2b6fdbf327abd9179533ef2435e03d33", "62",
     "Physical bytes are <![%e;[ with no spaces around the PE reference. Internal e is INCLUDE; section 4.4.8 pads its replacement with a leading and trailing space on inclusion, not physical source bytes. The included a1 CDATA v1 declaration yields historical OUTPUT a1=\"v1\"."),
    ("valid", "028", "3.4 [62]",
     "54ff25efe5fb6fa48bc51a3ebf48ee64ed07baa5de4ff5403267b9d4bfb672af", 70,
     "f97a3b22c87ca5da4105020b51d58376d61d6ada61f70ce818b18587d903427a", "62",
     "Literal <![INCLUDE[ needs no optional S; its a1 CDATA v1 declaration is included. Historical OUTPUT has a1=\"v1\"."),
    ("valid", "029", "3.4 [62]",
     "25cf799bca8135959efd948c681cabca9778aba2ee0553b6bfa5ab705c2688d7", 99,
     "f1bad605527c7896c8fc3ddf3a07f78539f7c949677c8924b342226d90a0a223", "63",
     "Literal <![IGNORE[ ignores the apparent a1 v1 declaration; the following a1 CDATA v2 declaration supplies historical OUTPUT a1=\"v2\". Raw SECTIONS cites [62], retained verbatim; actual keyword selects [63]."),
    ("valid", "030", "3.4 [62]",
     "12623056e79c1a01bebafd417e0a8f5c1cce915a766459b656ac855f54c98eb0", 57,
     "7e41ca5b731b791b7332ef74917969cd4e3d4008cfd3878ec097a074eace2383", "63",
     "Literal <![IGNORE[]]> has empty ignored contents and satisfies [63]. No defaults are declared; historical OUTPUT is <doc></doc>."),
):
    case_id = f'{category}-not-sa-{suffix}'
    uri = f'{category}/not-sa/{suffix}.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/xmltest/' + uri,
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': category, 'ENTITIES': 'both', 'ID': case_id,
                              'URI': uri, 'SECTIONS': sections,
                              **({'OUTPUT': f'valid/not-sa/out/{suffix}.xml'} if category == 'valid' else {})},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': 'production-satisfied' if category == 'valid' else 'production-violated',
        'RequiredCompanions': [{'Member': f'xmlconf/xmltest/{category}/not-sa/{suffix}.ent',
                                'Bytes': size, 'Sha256': companion_sha}],
        'Rationale': rationale + ' This is external-subset grammar relevance only, not a VC, retrieval or execution verdict; nonvalidating processors may omit external subset processing.'
    }

CURATED_PRODUCTIONS['valid-not-sa-030']['AdditionalRules'] = [{
    'Kind': 'production', 'Key': '62', 'Expectation': 'production-satisfied',
    'Rationale': 'The separate literal <![INCLUDE[]]> has empty extSubsetDecl and satisfies [62]; the same companion also has a distinct empty [63] IGNORE section. Neither declares defaults. Static grammar relevance only, not retrieval or execution.'
}]

# IBM P61 originals: conditionalSect alternatives in the external subset.
for attrs, sha, size, companion_sha, branch, rationale in (
    ({'URI': 'not-wf/P61/ibm61n01.xml', 'TYPE': 'not-wf', 'ID': 'ibm-not-wf-P61-ibm61n01.xml',
      'ENTITIES': 'parameter', 'SECTIONS': '3.4'},
     'b8eaae460dc3f2ddf0c43353d91bb0e9638c98007a8a5ff297a7890308e5cb1e', 140,
     'e4efd56f1287592e3bf53382f37b50551e5738e1326b94ca17280fe838f8794f', None,
     'External <![NOTINCLUDE[ matches neither includeSect nor ignoreSect, so it violates [61]; the declaration-shaped body does not repair the keyword.'),
    ({'URI': 'valid/P61/ibm61v01.xml', 'TYPE': 'valid', 'ID': 'ibm-valid-P61-ibm61v01.xml',
      'ENTITIES': 'parameter', 'SECTIONS': '3.4', 'OUTPUT': 'valid/P61/out/ibm61v01.xml'},
     'd922d085fc0f3d69593a2ae48712791bf5384c93bbcfb93eb88445347d581e58', 139,
     'ecb3782ae5234d81d370bed098b4ca4ef387da6a1d3560316ed1ddcd291e2313', '62',
     'External <![INCLUDE[ with closing ]]> satisfies [61] via [62]; the included body declares tiger EMPTY and animal ANY.'),
    ({'URI': 'valid/P61/ibm61v02.xml', 'TYPE': 'valid', 'ID': 'ibm-valid-P61-ibm61v02.xml',
      'ENTITIES': 'parameter', 'SECTIONS': '3.4', 'OUTPUT': 'valid/P61/out/ibm61v02.xml'},
     '4e5809df8121cd063810cb6f59c7372f94dea89f50c63308cf0762ea6dcdb62d', 110,
     '60f51d7a844381590a13fba04d21951619f1700a8773de25a3cf5ba10d85cf43', '63',
     'External <![IGNORE[ with closing ]]> satisfies [61] via [63]; its animal ANY declaration-shaped text is ignored, not parsed as a declaration. The internal subset declares animal EMPTY and the instance is <animal/>.'),
):
    member = 'xmlconf/ibm/' + attrs['URI']
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': member,
        'Catalog': f"xmlconf/ibm/ibm_oasis_{attrs['TYPE']}.xml",
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '61',
        'Expectation': 'production-satisfied' if branch else 'production-violated',
        'RequiredCompanions': [{'Member': member[:-3] + 'dtd',
                                'Bytes': size, 'Sha256': companion_sha}],
        'Rationale': rationale + ' Static original-byte grammar relevance only; no retrieval, validation or execution verdict. Nonvalidating processors may omit the external subset.',
        **({'AdditionalRules': [{
            'Kind': 'production', 'Key': branch, 'Expectation': 'production-satisfied',
            'Rationale': rationale + ' Static companion grammar relevance only, not an execution verdict.'
        }]} if branch else {})
    }

# IBM P62/P63 originals: byte-reviewed external subsets, not catalog-description guesses.
for category, stem, sha, size, companion_sha, rationale in (
    ("not-wf", "ibm62n01", "e0c5ebde36c5a230fc635439425b23eea7fc91a1430696a03b79e090d151429e", 214,
     "e0b975930202782376b3eb5fc4ba4d896ef37ffd03f152522dbf412dcefce5bf",
     "Lowercase include in <![ include [ is not the case-sensitive INCLUDE keyword."),
    ("not-wf", "ibm62n02", "68ce1fdf5625b2cb337f7275c3e0d9cebe05652df4d6dfaba1e19a1b14d32e8f", 211,
     "ce50068c5398a19e71199414e7ef7ba11d080ce2d76627a33b2cf6f02e89453c",
     "<![[INCLUDE[ inserts an extra [ between the opening <![ and INCLUDE."),
    ("not-wf", "ibm62n03", "b3d3fab03e99dfafb991e2005d0f29b26a88f945c94c6b6d827d916116ef9c57", 236,
     "2557c78f617431d4e3fcf243f20a21dbfe237e286de4c449662b07e79a21347e",
     "<?[INCLUDE[ starts with <? instead of the required <![."),
    ("not-wf", "ibm62n04", "07eb6d2c57c1693edbf9e37ea0b6499bb68a6718d56484db7f5e6cd34952f697", 216,
     "81a55317e0a1963686be8226a1e45ab178d9245218f01384281a1596f0593052",
     "<![[ has no INCLUDE keyword between the opening <![ and inner [."),
    ("not-wf", "ibm62n05", "88e12bc1be1560f72952b0b0981be017a2272e37790cd63d8a62ccfd11d20f82", 232,
     "6765090c6355041d9e641b775d419190d4a5eb66888d4cf6ed14d97aec4b8fee",
     "<![INCLUDE is followed by CRLF and declarations, with no required inner [."),
    ("not-wf", "ibm62n06", "28b493b8ae0f1770863c4cc00870edf34141c118107adb7d527b81f2ce1fea28", 263,
     "eddfa0ba3c27cc2eeddbcc4524b0e376c66c2a5985d1cb480e89620dccf985f1",
     "After <![ the declarations precede [INCLUDE; INCLUDE and its following [ must precede extSubsetDecl."),
    ("not-wf", "ibm62n07", "5bea42c24e22c3a2a9f5fdae95b19f1053d20254204f28ecefe329201be54dca", 211,
     "d3f709d3f4c303613b107a3dcfa39975779b5c7cf4dc77e77634946cafa104b9",
     "<![ INCLUDE [ opens correctly but reaches EOF without the required closing ]]>."),
    ("not-wf", "ibm62n08", "b51f1ba8f144e07d943e9817750016f2166df0b492a63a2c85638724617c199d", 221,
     "49272523f91c2ae1dd9a2013f3ce454d24740d7fabd43e38de45f8ea24fa08b7",
     "<![INCLUDE[ is followed by ]>, not ]]>; animal and tiger are already declared outside the section, contrary to the document comment."),
    ("valid", "ibm62v01", "934fee2069697757582a6e8eb04483715ac641fd71fca54e0d6ddd430f7043d2", 181,
     "2fe1e74d9845189b66a46c08de2d44f5f7aa6c6f0bd119d15be10c62c350e5e2",
     "<![INCLUDE[ has neither optional space; its body declares tiger EMPTY and animal ANY."),
    ("valid", "ibm62v02", "5612013d216e2856133fedf1c3605c0ef6d7f395c7f65aed49788f2273e20a08", 216,
     "7057b8136a67f51b72ecbc21b1ea3f044c9edde851026505d0391762de4eafb4",
     "<![ INCLUDE[ has space before INCLUDE only; both body declarations are included."),
    ("valid", "ibm62v03", "e8d0b3586c760534b891a2e294ea28944981667c1a002dee05215275aeb7d859", 213,
     "8632d0452759dd6b777250df5532c302137505b7ea138452b1bf49322b73bbba",
     "<![INCLUDE [ has space after INCLUDE only; both body declarations are included."),
    ("valid", "ibm62v04", "0278311816b88060e39c2066b199aac5828b2324bc72f6edb893a73d41e1840d", 225,
     "ca273a3987e8a3122f36112ff947cf1add4845ad9db6dce69c093081fa596806",
     "<![ INCLUDE [ has spaces on both sides of INCLUDE; both body declarations are included."),
    ("valid", "ibm62v05", "24717fa047d6f8e2813939bc4119c5e590eb5340df0b6d9d0ab29ba3857ea242", 191,
     "23f669c7de77563b03d0b5d6c17ac38390dffb13edff029c723bfe6ae7bd15bb",
     "The section body contains only CRLF: after EOL normalization the LF matches S in DeclSep, with no markup declaration; animal and tiger are declared in the document internal subset."),
    ("not-wf", "ibm63n01", "1f72dee66060dea3cf55effee76607f2118508f486d23632170da7cea42a266b", 188,
     "307a6f330a8786685a34437c985ac94c4c6eee4739d4b169c9db667136ef5965",
     "Lowercase ignore in <![ignore[ is not the case-sensitive IGNORE keyword."),
    ("not-wf", "ibm63n02", "1567b2676577df8e197f6af61db3acb99e800aec686bbfa3cc69acc9c82afb66", 222,
     "f8a508e3d77b5dc51bbacaf497c8b898e1afe2b8f815417916a8b410e4990f33",
     "<![[IGNORE[ inserts an extra [ between the opening <![ and IGNORE; the following declaration-shaped text does not repair that opener."),
    ("not-wf", "ibm63n03", "23262803868d28631ea638a8ac6cb6701d39cf21451ebe41deda50cdf8e0088d", 174,
     "3d641f7897e535c900e2bcf95c0d0e1fd4b73ed075f8fdeaad00e9e38e8bdd3f",
     "<?[IGNORE[ starts with <? instead of the required <![; this is an invalid section opener, not a claimed parser diagnostic."),
    ("not-wf", "ibm63n04", "4453588e2c82d5591540b98b07472bb12fe4b29df76267bf64094fd663375bda", 187,
     "78937854fcc26f831f667e7cbe963e367a8dd46c015c0e28a9a21c8489e452da",
     "<![[ omits the required IGNORE keyword between the opening <![ and inner [."),
    ("not-wf", "ibm63n05", "16a200bc50802a555e6c9e80537689ef2c7a648829ac27f5cf6de5106fb04b09", 193,
     "a646bd6c29d0a6dc741b7220e8e5bbc69dabecd9fb883aa95bd316b7157a1341",
     "<![IGNORE is followed by CRLF and ]]>, with no required inner [."),
    ("not-wf", "ibm63n06", "07dad6440ddfaf4487f5ef34f55ab2f5658a204c8d84e53b684f3bb558929a39", 245,
     "6c04d4b26d152b4039d4ea23d28ee0bb9e763fc99af79e4081c642f58fd5b30c",
     "After <![ the declaration-shaped text precedes [IGNORE; the required IGNORE keyword and inner [ are not in their required positions."),
    ("not-wf", "ibm63n07", "53eb00cf38ad61a82e5c4a89d25091eb93e48af938d61c531f79d85dce71d13d", 210,
     "9ffd3a5cdafcadf27c91e9f826507f1b99f6ac338cef83e94dbda741ecf9feee",
     "<![IGNORE[ opens correctly but has no closing ]]> before EOF; both declaration-shaped and comment-looking text remain ignored through EOF, not parsed as declarations or comments."),
    ("valid", "ibm63v01", "d698afef6a78a65a5eb46d6d0a5e30ff57d4b57f9bd3c9a79e7e01292bc8c5a5", 187,
     "310302051155ecee56025394500150c7a02eabf84ca8182c9539be8e3081b215",
     "<![IGNORE[ has neither optional space; its body is only CRLF, ignored as content, not parsed as XML declarations. The document internal subset declarations remain active."),
    ("valid", "ibm63v02", "cc0b4d32723a1d81779a62f7671c7be79ea234a94c4f5f5626ad8a739ae7d6b3", 188,
     "811cfd004b3a49d9d303cbbcfdf233f92748a232c86f7490798b3126307c99f8",
     "<![ IGNORE[ has space before IGNORE only; its body is only CRLF, ignored as content, not parsed as XML declarations. The document internal subset declarations remain active."),
    ("valid", "ibm63v03", "e3b9d56986c6cfb4628f0039cdce17720efe443356ba82b85d842b00c58588b9", 188,
     "fa91222245d2650460a01c5c555ed2aebe0680748daba00299481a961e16f8c3",
     "<![IGNORE [ has space after IGNORE only; its body is only CRLF, ignored as content, not parsed as XML declarations. The document internal subset declarations remain active."),
    ("valid", "ibm63v04", "c714ff574a64100eab61df60d3ff535cc73a87bfb7b5bad172727765c21b4059", 236,
     "eb3daa632a9fd7cde7d649f2539aed5a38e273bf8ecdab76ccc6a9f11c8d9ae9",
     "<![IGNORE[ has neither optional space; the animal EMPTY and tiger EMPTY declaration-shaped text is ignored, not parsed as XML declarations. The document internal subset declarations remain active."),
    ("valid", "ibm63v05", "45afa3becb000fa38cdf508b81cf5b8ad6558126427cc1be9cb30c25cd428466", 251,
     "3cd4982109f3764a093faf6c33c1c243207f3669f7569a20f93684c2d4f4019b",
     "<![ IGNORE [ has spaces on both sides of IGNORE; the animal EMPTY and tiger EMPTY declaration-shaped text is ignored, not parsed as XML declarations. The document internal subset declarations remain active."),
):
    production = stem[3:5]
    case_id = f'ibm-{category}-P{production}-{stem}.xml'
    uri = f'{category}/P{production}/{stem}.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': category, 'ID': case_id,
                              'ENTITIES': 'parameter', 'SECTIONS': '3.4',
                              **({'OUTPUT': f'valid/P{production}/out/{stem}.xml'} if category == 'valid' else {})},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': production,
        'Expectation': 'production-satisfied' if category == 'valid' else 'production-violated',
        'RequiredCompanions': [{'Member': f'xmlconf/ibm/{category}/P{production}/{stem}.dtd',
                                'Bytes': size, 'Sha256': companion_sha}],
        'Rationale': rationale + f' Static [{production}] relevance only, not retrieval, validation or execution; nonvalidating processors may omit the external subset.'
    }


# IBM P64/P65: finite role-specific original pins, not category-derived polarity.
for attrs, sha, size, companion_sha, links in (
    ({"URI":"not-wf/P64/ibm64n01.xml","TYPE":"not-wf","ID":"ibm-not-wf-P64-ibm64n01.xml","ENTITIES":"parameter","SECTIONS":"3.4"}, "d852bd7166445c5a4d2fb581248c45dbd0aeaba487eae3f34b38c5bfe04d84ba", 201,
     "8de8425bdc7b53fbf64f93774e87857ce0b44d732cd8d1783c8d4b4551f3f9ff", (
         ("64", "production-satisfied", "The complete local [64] body ends at the first ]]>. The <?[ is ordinary ignored data, not an illegal nested opener."),
         ("63", "production-satisfied", "The first ]]> completes the outer IGNORE section."),
         ("31", "production-violated", "Following ordinary text end is outside the completed section and cannot match extSubsetDecl."),
     )),
    ({"URI":"not-wf/P64/ibm64n02.xml","TYPE":"not-wf","ID":"ibm-not-wf-P64-ibm64n02.xml","ENTITIES":"parameter","SECTIONS":"3.4"}, "46b3ff5015d8528e32042d74f334ca77d234d9d291c719eedf9551bde8c3e74d", 178,
     "93fb48512fa2a497a49d221b5082a0944a6e28b232c52e8b423f32826f3b289c", (
         ("64", "production-satisfied", "The inner <![ and ]]> form a complete nested pair in the local body; the opener is legal in ignored content."),
         ("63", "production-violated", "The sole ]]> closes the inner pair, leaving the outer IGNORE section unclosed at EOF."),
     )),
    ({"URI":"not-wf/P64/ibm64n03.xml","TYPE":"not-wf","ID":"ibm-not-wf-P64-ibm64n03.xml","ENTITIES":"parameter","SECTIONS":"3.4"}, "2b9290953da1fb878a78160fa91b5d470ec3d76873ab7ef4ef6d5bb72537f9ac", 178,
     "4877a397b2ccc80d90612e568182b1c4b7441a24b4099a9aae5adbddf0c1ff8e", (
         ("64", "production-satisfied", "The local body has no nested opener and ends at the first ]]>, completing [64]."),
         ("63", "production-satisfied", "The first ]]> closes the outer IGNORE section."),
         ("31", "production-violated", "Following ordinary text end cannot match extSubsetDecl outside the completed section."),
     )),
    ({"URI":"not-wf/P65/ibm65n01.xml","TYPE":"not-wf","ID":"ibm-not-wf-P65-ibm65n01.xml","ENTITIES":"parameter","SECTIONS":"3.4"}, "d257bcc9d58ad77158cb38b117185bf34bac031b4bc510f86f1311b6d9cd0fc1", 319,
     "fe5f3431f9d43c09020216b3c9652434b60121fc175f2780a41e39ee90e8379c", (
         ("65", "production-satisfied", "The actual local ignored run contains CRLF and prose, excluding delimiters; the first ]]> terminates the run and closes the outer section, not an illegal character within Ignore."),
         ("64", "production-satisfied", "The body before the first ]]> is a complete local ignoreSectContents."),
         ("63", "production-satisfied", "The first ]]> completes the outer IGNORE section."),
         ("31", "production-violated", "The following ordinary text this is illegal is outside IGNORE and cannot match extSubsetDecl."),
     )),
    ({"URI":"not-wf/P65/ibm65n02.xml","TYPE":"not-wf","ID":"ibm-not-wf-P65-ibm65n02.xml","ENTITIES":"parameter","SECTIONS":"3.4"}, "34d5e881701f16a05cc748ad7a0e7ff6511b9b492cb81dd7193935e49873939a", 355,
     "cc5b2e9dca86a5a879c3de7ceba8de38012b6d496bca601dd5ca9f4376543c16", (
         ("65", "production-satisfied", "Local Ignore runs exclude <![ and ]]>, which are handled as delimiters rather than a blanket Ignore grammar failure."),
         ("63", "production-violated", "Two nested opens are balanced by two closes, leaving the outer section open. The final comment-like text is STILL ignored: its quoted <![ at zero-based byte 348 opens another nesting level. Depth is 2 at EOF, so the outer section lacks its closing delimiter."),
     )),
    ({"URI":"valid/P64/ibm64v01.xml","TYPE":"valid","ID":"ibm-valid-P64-ibm64v01.xml","ENTITIES":"parameter","SECTIONS":"3.4","OUTPUT":"valid/P64/out/ibm64v01.xml"}, "99963e91d5f1741627b4abf3d985e6a11309d11dcf07cf12e74ddeacb033982d", 234,
     "7f714f527c023c957d59f6c429e9afe65599335cf0b3a1dca7ebe9df0bfe9fe7", (
         ("64", "production-satisfied", "One nested pair occurs in the quoted prose '<![' and ']]>': quotes do not shield delimiters in IGNORE. The following <!ok is ordinary ignored data, not an opener."),
         ("63", "production-satisfied", "After all nested pairs, the final ]]> closes the outer IGNORE section."),
     )),
    ({"URI":"valid/P64/ibm64v02.xml","TYPE":"valid","ID":"ibm-valid-P64-ibm64v02.xml","ENTITIES":"parameter","SECTIONS":"3.4","OUTPUT":"valid/P64/out/ibm64v02.xml"}, "c70f2df930d03053a6407eaee24786d211f9ecf8735bd58a0a95fde09b86e49b", 282,
     "c0a10aa69dcbec6346d9f010737990126e896639584a15ae27ad36bdf8f9701a", (
         ("64", "production-satisfied", "Two nested pairs are balanced: one in quoted prose and one around declaration-shaped ignored text. Quotes do not shield delimiters."),
         ("63", "production-satisfied", "After all nested pairs, the final ]]> closes the outer IGNORE section."),
     )),
    ({"URI":"valid/P64/ibm64v03.xml","TYPE":"valid","ID":"ibm-valid-P64-ibm64v03.xml","ENTITIES":"parameter","SECTIONS":"3.4","OUTPUT":"valid/P64/out/ibm64v03.xml"}, "2448671bb147f059972be899d8f2ec37528be8b7caf50f398c975d376932e107", 386,
     "a7542fa3a432f5872f3a5a30b42a53a435dac633c03344eac184b511931a456f", (
         ("64", "production-satisfied", "Four nested pairs are balanced: one in quoted prose and three around declaration-shaped ignored text. Quotes do not shield delimiters."),
         ("63", "production-satisfied", "After all nested pairs, the final ]]> closes the outer IGNORE section."),
     )),
    ({"URI":"valid/P65/ibm65v01.xml","TYPE":"valid","ID":"ibm-valid-P65-ibm65v01.xml","ENTITIES":"parameter","SECTIONS":"3.4","OUTPUT":"valid/P65/out/ibm65v01.xml"}, "74f1fb178f9d7aa295600b43013c5ce3ecfd4d62db8367c132fca6115010bbed", 171,
     "e17bfef8223ca7a764c4c643078ea17040ea352d45f0213cc9249b84f2ff6d93", (
         ("65", "production-satisfied", "Actual Ignore runs contain physical CRLF and, within the nested pair, <!ELEMENT animal EMPTY> shaped text. They are not empty strings despite the catalog description."),
         ("64", "production-satisfied", "The nested delimiter pair is balanced and the surrounding ignored runs match [64]."),
         ("63", "production-satisfied", "After all nested pairs, the final ]]> closes the outer IGNORE section."),
     )),
    ({"URI":"valid/P65/ibm65v02.xml","TYPE":"valid","ID":"ibm-valid-P65-ibm65v02.xml","ENTITIES":"parameter","SECTIONS":"3.4","OUTPUT":"valid/P65/out/ibm65v02.xml"}, "2ecc95b2ee57488e4c0f7890fbc0c13d7fac73fbf13a97ab1e244050fdb8d507", 231,
     "ac91679bbdc126bc576c47d4fc24e4c7c2e83bc58400bc18a3ac71296e7dd28a", (
         ("65", "production-satisfied", "Actual Ignore runs contain physical CRLF, prose before and after the nested pair, and declaration-shaped text inside it; they are not empty strings."),
         ("64", "production-satisfied", "The nested delimiter pair is balanced and the surrounding ignored runs match [64]."),
         ("63", "production-satisfied", "After all nested pairs, the final ]]> closes the outer IGNORE section."),
     )),
):
    kind_key, expectation, rationale = links[0]
    member = 'xmlconf/ibm/' + attrs['URI']
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': member,
        'Catalog': f"xmlconf/ibm/ibm_oasis_{attrs['TYPE']}.xml",
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': kind_key,
        'Expectation': expectation,
        'Rationale': rationale + ' Static local grammar relevance only; no retrieval, validation or processor verdict. Nonvalidating processors may omit the external subset.',
        'RequiredCompanions': [{'Member': member[:-3] + 'dtd',
                                'Bytes': size, 'Sha256': companion_sha}],
        'AdditionalRules': [
            {'Kind': 'production', 'Key': key, 'Expectation': exp,
             'Rationale': reason + ' Static companion relevance only, not an execution verdict.'}
            for key, exp, reason in links[1:]]
    }


# Original P70-P72: local declaration syntax, not document verdict or error priority.
for production, stem, sha, expectation, rationale in (
    ('70', 'ibm70n01', '01712cfa1659d818b9e04cedac458ef61977ab69c4146247c10dbc1bc24f5d8e',
     'production-satisfied', 'The standalone snippets <!ENTITY aaa "aString"> and <!ENTITY % paaa "aString"> match GEDecl and PEDecl, hence EntityDecl. The intervening <root/> is illegal in intSubset, not a malformed GEDecl. The original path AND ID use P71 despite the ibm70 stem.'),
    ('71', 'ibm71n01', '7d4f8836e7071069c86de86ccb7643b5c7e74382308bca5066659f0ec12756cc',
     'production-violated', '<!ENTITYaaa "aString"> lacks S after the <!ENTITY keyword.'),
    ('71', 'ibm71n02', '700cff38e078cce8653d2a668c840450cca4763abf2456d31a223635147f0f75',
     'production-violated', '<!ENTITY aaa"aString"> lacks S between Name and EntityDef.'),
    ('71', 'ibm71n03', 'a9561e80031bad22d8cdd3d41e572da528057d6f82317e301712c4bfba1db0da',
     'production-violated', '<!ENTITY aaa> lacks required S and EntityDef after Name.'),
    ('71', 'ibm71n04', 'd7aba606dedd995509280e44b1e9ca3442929c3025db893c024c4b3c62fc678d',
     'production-violated', '<!ENTITY "aString"> has a quoted value where Name is required.'),
    ('71', 'ibm71n05', '0574f3ad686f634ca6efa42f944cf25c80a90de7396191f872a9a1d4c2c49b65',
     'production-violated', '<!ENTITY "aString" aaa> puts the value before Name; a quote cannot start Name.'),
    ('71', 'ibm71n06', 'ae693c1358d833f8faf2d74e5c79a224a864e7e8feb66b91c5c530ebd68b2467',
     'production-violated', '<!entity aaa "aString"> uses lowercase entity rather than the literal ENTITY keyword.'),
    ('71', 'ibm71n07', '7603a5467d62cfa995e430e6bac238fb16b153f51acbf31d3a17609ba744c378',
     'production-violated', '<!ENTITY aaa "aString" lacks the closing > before the internal subset ends.'),
    ('71', 'ibm71n08', 'd5aa6505f03988c957dd47e56f5f95f733fb7c3f85fb621dd7afd0f213ff04c7',
     'production-violated', '<ENTITY aaa "aString"> lacks ! in the required <!ENTITY opener.'),
    ('72', 'ibm72n01', '207f6ceb4ee6401b599e071910d3f4473686c40a3d0857c33395da3d0ac3af79',
     'production-violated', '<!ENTITY% paaa "<!-- comments -->"> lacks S before %.'),
    ('72', 'ibm72n02', '8666312bba15702ff300d20bf912de9a37ebc10bdf57a4ac81600792c169ef0c',
     'production-violated', '<!ENTITY % "<!-- comments -->"> lacks Name after % S.'),
    ('72', 'ibm72n03', 'acd75e51ce88d290e60ec16410a5f3fb79bdf5a4eb33ebf147a6d3207376b9bd',
     'production-violated', '<!ENTITY % paaa"<!-- comments -->"> lacks S between Name and PEDef.'),
    ('72', 'ibm72n04', 'b1937b6d2edaf1e33d6897fd2270666510339be51250a0c7ed9ebe7146cf3ba0',
     'production-violated', '<!ENTITY % paaa> lacks required S and PEDef after Name.'),
    ('72', 'ibm72n05', 'e80988e7e96dd5d8c569b34d0253d1581bca77a18c07205a9bbde0513f6bbdef',
     'production-violated', '<!ENTITY % "<!-- comments -->" paaa> puts the quoted value before Name.'),
    ('72', 'ibm72n06', 'ce7579ae3f37f5d7f4562df7cdb7e57301c24b3856df337e30be0053fd9c56d7',
     'production-violated', '<!ENTITY "<!-- comments -->" % paaa > puts the value before both % and Name; PEDecl requires % immediately after the first S.'),
    ('72', 'ibm72n07', '157c4bb5b8a10d61238d103b8973202d0f6af92f97e0dc4d4fe86002d3ce6e9e',
     'production-violated', '<!entity % paaa "<!-- comments -->"> uses lowercase entity instead of ENTITY.'),
    ('72', 'ibm72n08', '27adb722799030dc21fd306f5794a9553eac25f40225f7ba22d2f7f046264da1',
     'production-violated', '<!ENTITY % paaa "<!-- comments -->" lacks its closing > before the following %paaa;.'),
    ('72', 'ibm72n09', '6746590810096391a4080bf2d8b95a98a57a5aef89d99dd5848454b71b22f201',
     'production-violated', '<!ENTITY% paaa "<!-- comments -->" !> has TWO faults: missing S before %, and an extra ! between PEDef S? and >. The catalog comment mentions only the closing sequence.'),
    ('70', 'ibm70v01', '128f423e14c8d73b7209c96f5693ce701e80610bfa9b184ac0a1d7fe1ddf18b6',
     'production-satisfied', 'ge1 is an internal GE with EntityValue; ge2 is an unparsed external GE with SYSTEM "image.jpg" NDATA JPGformat. pe1 is an internal PE whose EntityValue contains an ATTLIST declaration; pe2 is an external PE with PUBLIC "-//w3c//any" "ibm70v01.ent". The sole required companion is a 17-byte comment. JPGformat is declared by a SYSTEM "JPGFormat" notation; these JPG identifiers are inert, not fetched resources. &ge1; is bypassed in the pe1 entity value, then recognized in the attribute default when %pe1; is included. The instance explicitly supplies att2="any". Its historical OUTPUT retains a DOCTYPE with the JPGformat notation and the explicit att2 value; it is not default-insertion evidence.'),
):
    category = 'valid' if stem.endswith('v01') else 'not-wf'
    directory = '71' if stem == 'ibm70n01' else production
    uri = f'{category}/P{directory}/{stem}.xml'
    case_id = f'ibm-{category}-P{directory}-{stem}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'parameter' if category == 'valid' else 'none', 'SECTIONS': '4.2'}
    if category == 'valid':
        attrs['OUTPUT'] = f'valid/P70/out/{stem}.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production, 'Expectation': expectation,
        'Rationale': rationale + ' Static original-byte relevance only; no parser verdict, diagnostic priority, validation, canonical-output or execution credit.'
    }
    if stem == 'ibm70n01':
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [
            {'Kind': 'production', 'Key': key, 'Expectation': exp,
             'Rationale': reason + ' Local syntax only; no execution ordering or processor attribution.'}
            for key, exp, reason in (
                ('71', 'production-satisfied', 'The standalone <!ENTITY aaa "aString"> matches GEDecl.'),
                ('72', 'production-satisfied', 'The standalone <!ENTITY % paaa "aString"> matches PEDecl.'),
                ('28b', 'production-violated', 'The literal <root/> inside the internal subset is neither markupdecl nor DeclSep.'),
            )]
    elif category == 'valid':
        CURATED_PRODUCTIONS[case_id]['RequiredCompanions'] = [{
            'Member': 'xmlconf/ibm/valid/P70/ibm70v01.ent', 'Bytes': 17,
            'Sha256': 'cb59c35a2782b13c505da766751f787557c36f47ae94a0dc9e0fec4870dcc9d0'
        }]
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [
            {'Kind': 'production', 'Key': key, 'Expectation': 'production-satisfied',
             'Rationale': reason + ' Static declaration relevance only, not retrieval, validation or execution.'}
            for key, reason in (
                ('71', 'ge1 and ge2 match GEDecl.'),
                ('72', 'pe1 and pe2 match PEDecl.'),
                ('73', 'ge1 witnesses EntityValue; ge2 witnesses ExternalID with NDataDecl. No external parsed GE without NDATA is present.'),
                ('74', 'pe1 witnesses EntityValue and pe2 witnesses ExternalID.'),
                ('75', 'ge2 uses SYSTEM; pe2 uses PUBLIC with both public and system literals.'),
                ('76', 'ge2 has NDATA JPGformat, whose notation is declared.'),
            )]


# Original P54/P55: attribute declaration grammar, not value-validity credit.
for production, suffix, sha, rationale, additional in (
    ('54', 'n01', '9b38e4726dc336835316aec5a0f1dc0d324870baa6137b8a081f1789959d77f1',
     'BOGUSATTR is none of StringType, TokenizedType or EnumeratedType; the unused a declaration still violates AttType.', ()),
    ('54', 'n02', '70fb852eda97a9e4401efa67848cfbf88b638853cb16211037b051399bd2dfbc',
     'Bare PCDATA is not an AttType. Mixed content uses #PCDATA in element declarations, not an attribute type; a is instantiated with att="23".', ()),
    ('54', 'v01', 'dec5604c178f9f1bb6be67d72c6bd3d07cf555e1fa4d0a281cd19aed32472370',
     'Declarations witness CDATA, all seven TokenizedType keywords ID/IDREF/IDREFS/ENTITY/ENTITIES/NMTOKEN/NMTOKENS, enumeration (good|bad), and one NOTATION attribute with singleton (UTF-8). ENTITY/ENTITIES instance values are unparsed entity names xmltech and IBMlogo, not resource retrieval. jattr2="good" and jattr3="fixed" are explicit; implied jattr4 is absent, so this is not evidence of default insertion.',
     (('55', 'CDATA declarations on b and j.'), ('56', 'All seven tokenized type keywords occur in declarations.'), ('57', 'Enumeration and NotationType alternatives both occur.'), ('58', 'iattr1 is NOTATION (UTF-8), one notation alternative.'), ('59', 'battr2 is (good|bad), two Nmtokens.'))),
    ('54', 'v02', 'cd31b75ac43ed938d93f8aa4ee85b6531663c192a91c0280e51fabaf9922c92f',
     'x declares CDATA and is instantiated with Madhu; y declares NMTOKENS and has the single digit-leading Nmtoken 1.a.name.token.but.not.a.name, legal as Nmtoken but not Name. z declares enumeration (x|y) but is not instantiated.',
     (('55', 'x attr is CDATA.'), ('56', 'y attr is NMTOKENS; value syntax is a separate question.'), ('57', 'Unused z attr declares the Enumeration alternative.'), ('59', 'Unused z attr declares (x|y), two Nmtokens.'))),
    ('54', 'v03', '25e4290f9767e52f3c18d04a59073a945bca7fb879fda5c2be58b88c983070f6',
     'a att declares CDATA and is instantiated with hello world.', (('55', 'The declaration uses the exact literal CDATA.'),)),
    ('55', 'n01', '5b1eab0e52885db5e475184d76a40ffe675e675fa52237f5dce61430ec8ec8bd',
     'Lowercase cdata does not match the exact StringType literal CDATA. The a declaration is unused.', ()),
    ('55', 'n02', '7ba25ba4da1c3cd5839937181360916c22fba64c59bf46f0f2de3532f54fcd21',
     '#CDATA is not the StringType literal CDATA, nor the Mixed marker #PCDATA. The a declaration is unused.', ()),
    ('55', 'n03', '81bca19ba482a2bc2d139f6f43a4e80c202d2323d31ef708d54b0fb11242a3e0',
     'Mixed-case CData does not match the exact StringType literal CDATA. The a declaration is unused.', ()),
    ('55', 'v01', '11a182287d068fc8fec405244bc32be9cb951405eff07ec2baa2e82798e86b12',
     'a att uses the exact StringType literal CDATA and is instantiated with Hello.', ()),
):
    category = 'not-wf' if suffix.startswith('n') else 'valid'
    stem = f'ibm{production}{suffix}'
    case_id = f'ibm-{category}-P{production}-{stem}.xml'
    attrs = {'URI': f'{category}/P{production}/{stem}.xml', 'TYPE': category,
             'ID': case_id, 'ENTITIES': 'none', 'SECTIONS': '3.3.1'}
    # P54 v01 has an archived out member but NO explicit catalog OUTPUT.
    if category == 'valid' and (production, suffix) != ('54', 'v01'):
        attrs['OUTPUT'] = f'valid/P{production}/out/{stem}.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-violated' if category == 'not-wf' else 'production-satisfied',
        'Rationale': rationale + ' Static lexical relevance only, not validation, retrieval, output comparison or execution.',
        'AdditionalRules': [
            {'Kind': 'production', 'Key': key, 'Expectation': 'production-satisfied',
             'Rationale': reason + ' Declaration grammar only, not value validity or full conformance.'}
            for key, reason in additional]
    }



# Original P57/P58/P59: local grammar is not the first failing AttDef slot.
# Catalog categories and OUTPUT presence are source data, not inferred verdicts.
ENUMERATED_FIXTURES = (
    ("57", "n01", "not-wf", "a6721cd0b7c8e70724837c9d236e1ae9697f06320c7cff23b46fca6c6821f7cd",
     "NMTOKEN is a complete legal TokenizedType [56] and AttType [54]. The next (a|b) occupies DefaultDecl [60], not a second type: it violates [60] and AttDef [53]. NMTOKEN (a|b) is not EnumeratedType [57]. Independently root is EMPTY but contains text; the syntax failure precedes that validity issue.",
     [["production","56",True],["production","54",True],["production","60",False],["production","53",False]]),
    ("58", "n01", "not-wf", "87c20d95395eaf1dd24f74eade5ec4c6c822608542c2d61408235043a52f0b54",
     "Lowercase notation is not the exact NOTATION keyword; the unused one declaration violates [58].",
     []),
    ("58", "n02", "not-wf", "833b13dc002b5c82429cb20c86fdd63e7c0eed96adc31546fffad25d1d3b5779",
     "NOTATION this) lacks the required opening parenthesis.",
     []),
    ("58", "n03", "not-wf", "e61e4cf246dd8ae308d6c6c83730ee95afbbbb454ac400ff1933048580d79d45",
     "NOTATION () lacks the required Name.",
     []),
    ("58", "n04", "not-wf", "ab851eadfac45941e3444b4e058085a45b5e0b304a46b066e8defb64b6638a50",
     "NOTATION (this lacks the closing parenthesis before #IMPLIED.",
     []),
    ("58", "n05", "not-wf", "addf93fd49f139cb2d913a935e9a7427ed287a7e420c8afd0d5bfc0dcac57bab",
     "(this) is a legal Enumeration [59], hence EnumeratedType [57] and AttType [54]. NOTATION then appears in the DefaultDecl slot and violates [60]/[53]; this is not a corrupt enumeration. The whole reordered (this) NOTATION is not NotationType [58].",
     [["production","59",True],["production","57",True],["production","54",True],["production","60",False],["production","53",False]]),
    ("58", "n06", "not-wf", "027125a2fc69ee42c0f38c10cdbba84ac4786f311f6cb67875bb0461f7b242be",
     "NOTATION (this,that) uses comma instead of pipe. three is unused and undeclared as an element; neither fact repairs the declaration syntax.",
     []),
    ("58", "n07", "not-wf", "c284375b01607f1d1b58248cb53cdf9fecf4aa30c24d012aaed23e7f94b94a60",
     "NOTATION(this) lacks mandatory S after NOTATION; three is unused.",
     []),
    ("58", "n08", "not-wf", "dc737932b039871c9fa54d06577497106f1c560e20a84d8614facc862d922568",
     "NOTATION (\"this\") has quotes where Name is required; three is unused.",
     []),
    ("59", "n01", "not-wf", "eecfa7e7c2251b8c28f911a6c61ba2eb3b121a5641c9c88b4a8ef274d1320bec",
     "() lacks the mandatory first Nmtoken; pipe and further tokens are optional, not mandatory.",
     []),
    ("59", "n02", "not-wf", "0e21c19bf386e79a02588c0de6b64b764b9b481c4e254f6f0f2ee4658fa351d8",
     "(enum lacks the closing parenthesis.",
     []),
    ("59", "n03", "not-wf", "aeff664bd082bdecb42940032eeb0fefa944123bc2490216d51052fa06bed029",
     "(enum,two) uses comma instead of pipe.",
     []),
    ("59", "n04", "not-wf", "1cb5d12549c90339a01aafa91c4e2e1ec3143dc41b01d77cc7f999b8a7166c4d",
     "(\"enum\") quotes a token where bare Nmtoken is required.",
     []),
    ("59", "n05", "not-wf", "24ac0a2c7ad0de39273338a5445d9d67ed2194178aa8b5cd651e51c56cea9acd",
     "enum) lacks opening parenthesis, just like n06. Catalog prose claims missing white space, but the archived declaration and instance comment show missing opening parenthesis. Distinct full XML bytes and IDs are retained.",
     []),
    ("59", "n06", "not-wf", "780fd6fad177d276e0086077e22aaa262526bcfdf6d3d471dcb9038ea268d143",
     "enum) lacks opening parenthesis, just like n05; full XML hash differs because the instance prose differs.",
     []),
    ("58", "i01", "invalid", "0c8573d3eb53d4f55a70744ed0dc96a94776d7898b807c52afc67931be2b615d",
     "NOTATION (base64|uuencode) satisfies [58]. Selected raw is declared as a notation but is NOT listed; Notation Attributes is violated by membership, not missing declaration. blob is non-EMPTY; no default or resource retrieval is involved.",
     [["VC","notatn",False]]),
    ("58", "i02", "invalid", "33f8c0dc09df4f6119aab7183f73e5fa7103bff0b50b3ea1b03b08a033894c00",
     "NOTATION (base64|uuencode|raw|ascii) satisfies [58]. Selected raw IS listed, but raw AND unselected ascii lack notation declarations. Notation Attributes is violated independently of selection; declaring only raw would leave ascii erroneous. No repaired input substitutes for these original bytes.",
     [["VC","notatn",False]]),
    ("59", "i01", "invalid", "5ec1c803b02a7500bde0aa6a0e17835ba389f0d515b0758efd951d848ccb3e5f",
     "(one|two) satisfies [59]; explicit ONE matches neither case-sensitive Nmtoken, violating Enumeration. Element declarations named one/two are irrelevant to token membership.",
     [["VC","enum",False]]),
    ("57", "v01", "valid", "10cbdab9916cda152db7e788a0306dbd31c792f01b096102f4ca546c996146eb",
     "a att (a|b) and b att NOTATION (a|b) witness both [57] alternatives, [59] and [58]. a and b notation names are declared; both elements are ANY, not EMPTY. Actual <a/><b/> omit both #IMPLIED attributes: no selected enumeration or notation value and no default insertion are witnessed. Separate notation/element namespaces allow the shared names; no ancillary validity violation is established by this source inspection.",
     [["production","58",True],["production","59",True]]),
    ("58", "v01", "valid", "6f7a5228dea3db4001039d77905d34683a16cc9886ccb6ec00776920fc7aa6fa",
     "Five declarations witness singleton/multiple notation names and optional S. this/that are declared, each element is ANY and has one NOTATION attribute, with distinct alternatives. None of one through five is instantiated: declaration-only, no selected value witness.",
     [["VC","notatn",True],["VC","OneNotationPer",True],["VC","NoNotationEmpty",True],["VC","NoDuplicateTokens",True]]),
    ("58", "v02", "valid", "3872de709aee34c8e5c8225128ec83a2a56a46bd25408b9fd55cbade9d035f14",
     "blob uses explicit base64, listed in (base64|uuencode|raw); all three are declared notations. blob is #PCDATA, not EMPTY, and has only one NOTATION attribute; alternatives are distinct. No default insertion or system-identifier retrieval is witnessed.",
     [["VC","notatn",True],["VC","OneNotationPer",True],["VC","NoNotationEmpty",True],["VC","NoDuplicateTokens",True]]),
    ("59", "v01", "valid", "97c94faeda93a5c01b248c138fd631e783a21fe6c0a3b139c78761b119e71bf3",
     "Six lexical enumeration patterns are legal; repeated two attr declarations do not combine into one list: XML uses the first binding (enum). The later declarations are ignored for binding. No one/two instance appears, hence no value-membership or default-insertion witness.",
     []),
    ("59", "v02", "valid", "35366668a5f2d18b28fe1863ed19e829d4c8bb77a5649369b0c10dae89cec691",
     "num value is explicitly one, a listed Nmtoken in (one|two). This witnesses Enumeration membership, not a reference to the separately declared element one.",
     [["VC","enum",True]]),
)
for production, suffix, category, sha, rationale, additional in ENUMERATED_FIXTURES:
    stem = f'ibm{production}{suffix}'
    case_id = f'ibm-{category}-P{production}-{stem}.xml'
    attrs = {'URI': f'{category}/P{production}/{stem}.xml', 'TYPE': category,
             'ID': case_id, 'ENTITIES': 'none', 'SECTIONS': '3.3.1'}
    if category != 'not-wf':
        attrs['OUTPUT'] = f'{category}/P{production}/out/{stem}.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-violated' if category == 'not-wf' else 'production-satisfied',
        'Rationale': rationale + ' Static original-byte relevance only; no execution or whole-document validity verdict.',
        'AdditionalRules': [
            {'Kind': kind, 'Key': key,
             'Expectation': ('production-' if kind == 'production' else 'constraint-') +
                            ('satisfied' if satisfied else 'violated'),
             'Rationale': rationale + (' Validation-only VC, not mandatory nonvalidating rejection.'
                                      if kind == 'VC' else ' Local production judgment, not a parser diagnostic.')}
            for kind, key, satisfied in additional]
    }

# Original P51: expanded Mixed syntax is separate from validation-only VCs.
for suffix, sha, rationale in (
    ('n01', 'deca7aefd3dc593ee2be8beb68b1f6a22332a44e3ab873279e1a2d222c5dfff2', '(#pcdata)* has the wrong-case keyword; #PCDATA is exact.'),
    ('n02', 'f67057a9bf2c2eda2d0b44ed9afc39da3f3bc347cbcab8ad285ae2c4eb00e2b6', '( a | b|#PCDATA)* puts #PCDATA after Names rather than first.'),
    ('n03', 'da08375141aca968a6565b4b7d471717addc982019011cc6ebf6b45d33e570ae', '( #PCDATA a )* lacks | before Name a.'),
    ('n04', '619c3f6dd3dedb25f4c172297b0b4d9dc089e53ee57bb277ed6561131d3f1865', '(#CDATA) uses #CDATA rather than #PCDATA.'),
    ('n05', '429ef19fc9bd673b32af73ec6a28407a12cd653de0c38f6eb7848cbe80087611', '( #PCDATA | a ) lacks the required adjacent * after ) when Names occur.'),
    ('n06', '15028efca3d6d47cd25c0249c3070a3ee1717f5fe1362e30395434ca49a48348', '( #PCDATA | a ]* closes with ] instead of ).'),
    ('n07', '56508db3441bdf538145457d5663100ac0dca943a93483baee681397ec618c07', '( #PCDATA * lacks closing ); bare * cannot follow #PCDATA.'),
    ('i01', 'daee97bdd1c378d95f43c216a84a2bdf47441ed437ef31837044664a1ad5ae11', 'External e expands to " (#PCDATA|  c|b|a)* ": legal [51] after DTD PE padding, but mixed1 supplies ( and mixed2 supplies ). Proper Group/PE Nesting is violated even though e is unused. Only a and b are instantiated under root.'),
    ('i03', 'cd366ef30f6afa170fcd12a1cf992628ad7297d82dfb11c6b54be3cf6eccf1e3', 'Internal e (#PCDATA|a|a|b|c)* satisfies [51] lexically; Name a actually occurs twice, violating No Duplicate Types. e is unused; only a and b are instantiated under root. There is no SYSTEM identifier; the archived ibm51i03.dtd is unrelated.'),
    ('v01', 'd4cd10d0a95f8fdd15ccb22f3f69eedf0d67f2ea53d6c9e2e72936eefcf0ee5e', 'All a through i declarations satisfy [51]: a/c use legal (#PCDATA)* with optional S; b/g/h/i use legal (#PCDATA) with optional S; d/f include c and e includes c,b,a, requiring )*. Actual root children are a,b,c,d,e; d contains c and e contains a,b,c, alongside text. f,g,h,i are declaration-only examples.'),
    ('v02', 'c536cc8f463d440a0b895da067c46ea442e364c13eb1cbf323a55e0bce6a0f77', 'External declarations satisfy [51]. mixed0 is included inside mixed1 EntityValue without section 4.4.8 padding (section 4.4.5); mixed1 is then padded on DTD inclusion, supplying the whole (#PCDATA|c)* group to d. mixed1.5 supplies c| b without parentheses inside the literal e group (#PCDATA|  c| b  |a)*. mixed2 supplies the whole ( #PCDATA ) group to i. All group parentheses remain properly nested. Actual root children are a,b,c,d,e; d contains c and e contains a,b,c, alongside text. f,g,h,i are unused.'),
):
    category = {'n': 'not-wf', 'i': 'invalid', 'v': 'valid'}[suffix[0]]
    stem = f'ibm51{suffix}'
    uri = f'{category}/P51/{stem}.xml'
    case_id = f'ibm-{category}-P51-{stem}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'parameter' if suffix in ('i01', 'v02') else 'none', 'SECTIONS': '3.2.2'}
    if category != 'not-wf':
        attrs['OUTPUT'] = f'{category}/P51/out/{stem}.xml'
    pin = {
        'Member': 'xmlconf/ibm/' + uri, 'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '51',
        'Expectation': 'production-violated' if category == 'not-wf' else 'production-satisfied',
        'Rationale': rationale + ' Static original-byte review only; no parser, validation, retrieval, output comparison or execution credit.'
    }
    if category == 'not-wf':
        pin['Rationale'] += ' The malformed aElement declaration is unused but remains a syntax error.'
    if suffix in ('i01', 'v02'):
        length, companion_sha = {
            'i01': (375, 'ee142998a57a5391a542e0ce05517e0f86a311579171f5ab39cd99e5b61f4a33'),
            'v02': (495, '153022f97bc8794b8852abe35a07927843b697eda711cf56b6226a499a260893'),
        }[suffix]
        pin['RequiredCompanions'] = [{'Member': 'xmlconf/ibm/' + uri[:-3] + 'dtd',
                                      'Bytes': length, 'Sha256': companion_sha}]
    if suffix in ('i01', 'i03', 'v02'):
        pin['AdditionalRules'] = [{
            'Kind': 'VC', 'Key': 'vc-MixedChildrenUnique' if suffix == 'i03' else 'vc-PEinGroup',
            'Expectation': 'constraint-satisfied' if suffix == 'v02' else 'constraint-violated',
            'Rationale': rationale + ' This VC is independent of expanded lexical syntax and instance use; no validating result is claimed.'
        }]
    CURATED_PRODUCTIONS[case_id] = pin


# External general parsed entities: [78] applies to companions, not document entities.
for suffix, sections, sha, size, companion_sha, rationale in (
    ('001', '2.11', '4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f', 6,
     '88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142',
     '001.ent is Data followed by CRLF; independently, section 2.11 makes that pair one LF.'),
    ('002', '2.11', 'a21bb4efbbb6f1020846ecf7da734576f465a32f497fbd7680dd1c147465c564', 4,
     'cec3a9b89b2e391393d0f68e4bc12a9fa6cf358b3cdf79496dc442d52b8dd528',
     '002.ent is exactly four bytes Data with NO CR or LF, despite catalog prose claiming a carriage return; section 2.11 has no line break to normalize in this companion.'),
    ('004', '2.11', '08e2d2ba237a5985b49dcb2ab9453329c678c492cd7cddba8218f3c6d988c7a3', 5,
     '33b856bd5d62470e1ac0ff19b94de1d1e0e6890e7fdd6b710fe4ac8002db19dc',
     '004.ent is Data followed by a final CR without LF; independently, section 2.11 makes that CR one LF.'),
    ('006', '2.11 3.2.1 3.2.2 4.2.2 [48] [51] [75]', 'd2087725919a792b82da03a9654df30867b9eef0f92cc2aef3d0baaa83e98bc7', 29,
     'dc562259324eb46655ddb2c4ee8ef7ae13cd6ee897f613a238c69e86c3ab2074',
     '006.ent contains Data, two complete <e/> tags and More data, with four CRLF pairs including the final pair. Its embedded markup is content, not plain character data only. Independently, section 2.11 makes each pair one LF. Raw [48]/[51]/[75] are retained, not authenticated as the actual companion grammar; the document declares mixed content (#PCDATA|e)*, not children/choice.'),
    ('009', '2.11', '63e417df35ef9048f151959e1ecc9853c919793a355c3271a4c6e2c3eccb6833', 1,
     '9d1e0e2d9459d06523ad13e28a4093c2316baafe7aec5b25f30eba2e113599c4',
     '009.ent consists solely of one CR byte; independently, section 2.11 makes it one LF.'),
    ('011', '2.11 4.2.2 [75]', 'b0a9b635d65106b859546ca951ec72436f38d5161c56baf2a8c14ac376395bf5', 7,
     '1038889577ed3cafab85d810185fa404f7fd6726d96da8157376eef69a982a6b',
     'The document declares e with PUBLIC "a not very interesting file" and the required system literal "011.ent". The companion is xyzzy followed by final CRLF; independently, section 2.11 makes that pair one LF. Raw [75] concerns ExternalID in the declaration, not the companion extParsedEnt grammar.'),
    ("003", "3.1 4.1 [43] [68]", "fe1032121dac1e7fc44f44ea9d2517526b9f87d9191a5039d773ee1cb30901ff", 0, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
     "003.ent is present and authenticated, exactly zero bytes: empty content satisfies [78]; this is not an absent member. Archived OUTPUT is <doc></doc>."),
    ("005", "3.2.1 4.2.2 [48] [75]", "05cb6f6ae116abc41fc591d10a0ac864a7dc80461bd7a9290b1d8b66a8b45a31", 12, "c292234fe40dcb0fc1f607a2800dfe490f36ef5f177c56fe2e8015c4caaa3e83",
     "005.ent is <e/><e/><e/>: three complete empty elements in ONE parsed entity, not three entities or a document with three roots. The document declares doc (e*) and e EMPTY; archived OUTPUT expands each empty-element tag."),
    ("007", "4.2.2 4.4.3 [75]", "1793603be7fe8e19d6e91e6507d4e3ed7369d9205c922011b999e5dc4daa28b1", 4, "61b1aa38c5a8f5435365a305d8599596174b488061f4be92529a7744ac7d0d19",
     "007.ent starts FF FE, a UTF-16LE encoding signature, followed by Y. The signature is not content; archived OUTPUT is <doc>XYZ</doc>."),
    ("008", "4.2.2 4.3.3. 4.4.3 [75] [80]", "90b0c697fa6ff2d3bbc8e11118c370a5392d30e5ccd0e3021a95c6e428f6622d", 54, "ea540f674582133e7e1acef49cf827ff84f05aaeddb7730cc3674a5d9c9f9c6e",
     "008.ent has a UTF-16LE signature and TextDecl <?xml encoding=\"UTF-16\"?> followed by Y. Neither signature nor TextDecl is replacement content; archived OUTPUT is <doc>XYZ</doc>. Raw 4.3.3. punctuation and [75]/[80] are retained."),
    ("012", "4.2.1 4.2.2", "a029dbd3f2a6cb0789d4d235352cb2619d628cb47567b55d6e7a154960c75981", 4, "32f13a974afa450e890ed58f71607354f33a315c7d10bacb7ae8b7001165c763",
     "The full chain is document &e1; -> internal e1=&e2; -> internal e2=&e3; -> external e3 SYSTEM \"012.ent\" -> companion &e4; -> internal e4=&e5; -> internal e5=\"(e5)\". Archived OUTPUT is <doc>(e5)</doc>; these are general references, not parameter entities."),
    ("013", "3.3.3", "1723060ac407c832ac214328d2b239da5780ad58625c5035537759ccefa74377", 4, "7346fe36a6a63ecad9e4bd4759c96bb68bde1e20415729063803ca1fde0fb9ae",
     "013.ent is only <e/>, with NO explicit attributes. The document internal DTD supplies a1 CDATA \"a1 default\" and a2 NMTOKENS \"a2 default\"; archived OUTPUT includes both defaults. [78] alone does not establish defaulting or attribute normalization."),
    ("014", "4.1 4.4.3 [68]", "f207ef640e0f7f54063461010925fb9f3a2975fd85b2bbaed2c948258208488c", 12, "1d7f05ec53de9d2f12ee64a073b30bf01914b072eee2e53f36df2278c72f19c2",
     "014.ent starts FF FE FF FE: the first pair is the UTF-16LE encoding signature, the second decodes to literal U+FEFF content followed by data. Archived UTF-8 OUTPUT retains U+FEFF before data; stripping both pairs would lose content."),
):
    case_id = f'valid-ext-sa-{suffix}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': f'xmlconf/xmltest/valid/ext-sa/{suffix}.xml',
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': 'valid', 'ENTITIES': 'both', 'ID': case_id,
                              'URI': f'valid/ext-sa/{suffix}.xml', 'SECTIONS': sections,
                              'OUTPUT': f'valid/ext-sa/out/{suffix}.xml'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '78',
        'Expectation': 'production-satisfied',
        'RequiredCompanions': [{'Member': f'xmlconf/xmltest/valid/ext-sa/{suffix}.ent',
                                'Bytes': size, 'Sha256': companion_sha}],
        'Rationale': 'The required companion bytes satisfy [78] extParsedEnt = TextDecl? content, with ' +
                     ('a TextDecl. ' if suffix == '008' else 'no TextDecl. ') +
                     'This judgment applies to the external parsed GENERAL entity, not the document entity. ' + rationale +
                     ' Production satisfaction is separate from EOL normalization and section 4.4.3 inclusion: validating processors must include replacement text; nonvalidating processors may omit this external general entity but must inform the application if recognized and unread. These are not the prior parameter-entity cases. Static companion verification and historical catalog OUTPUT do not prove retrieval or execution and grant no external I/O permission.'
    }

CURATED_PRODUCTIONS['valid-ext-sa-008']['AdditionalRules'] = [{
    'Kind': 'production', 'Key': '77', 'Expectation': 'production-satisfied',
    'Rationale': 'The authenticated UTF-16LE companion begins, after its encoding signature, with <?xml encoding="UTF-16"?> matching [77] TextDecl with optional VersionInfo absent and required EncodingDecl present. This scoped curated link is not a raw SECTIONS citation, document XMLDecl, retrieval or execution verdict.'
}]

# Malformed external general entities: distinguish lexical and contextual roles.
for suffix, sections, sha, size, companion_sha, links in (
    ('001', '4.1', '7413c78c5585ab099ba5a97d53dd4ecfb7e746163ace96fa466a1cfa83420067', 3,
     '49b6786f2e0c8eeb84fb4a05205c849cca90235160ffbf8b4bc722317bb7bfe0', (
         ('production', '68', 'production-satisfied',
          'The actual companion is exactly &e;, lexically matching [68] EntityRef; lexical satisfaction does not discharge its WFCs.'),
         ('WFC', 'norecursion', 'constraint-violated',
          'In the declaration context e SYSTEM "001.ent", document &e; includes companion &e;, directly referencing the same parsed general entity recursively. This is No Recursion, not malformed EntityRef syntax.'))),
    ('002', '4.3.1 4.3.2 [77, 78]', 'a21bb4efbbb6f1020846ecf7da734576f465a32f497fbd7680dd1c147465c564', 48,
     'b072c32fb4e974a4f37abe54f662c39498b39a4465efe37ad298da4620c6e478', (
         ('production', '77', 'production-violated',
          'Initial <?xml version="1.0" standalone="yes"?> lacks required EncodingDecl and contains standalone, which TextDecl does not permit. It is not a document XMLDecl.'),
         ('production', '78', 'production-violated',
          'There is no legal TextDecl? content alternative: the initial construct fails [77], and omitting TextDecl cannot make reserved xml a legal PITarget in content.'))),
    ('003', '2.6 [17]', 'fe1032121dac1e7fc44f44ea9d2517526b9f87d9191a5039d773ee1cb30901ff', 84,
     '6d8b899804ebd90ad920a49858c44b91274bd3ed8270f4b187a0837270d55084', (
         ('production', '77', 'production-satisfied',
          'The first <?xml version="1.0" encoding="UTF-8"?> is a legal initial TextDecl with required EncodingDecl. This prior context does not authorize a second declaration.'),
         ('production', '17', 'production-violated',
          'The second identical <?xml...?> occurs in content, not another declaration slot; xml is excluded by [17] PITarget, in every case combination.'),
         ('production', '78', 'production-violated',
          'After the valid initial [77], [78] permits only content, not a second TextDecl. The second construct cannot be a legal PI; omitting the first declaration also cannot yield legal content.'))),
):
    case_id = f'not-wf-ext-sa-{suffix}'
    kind, key, expectation, rationale = links[0]
    CURATED_PRODUCTIONS[case_id] = {
        'Member': f'xmlconf/xmltest/not-wf/ext-sa/{suffix}.xml',
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': 'not-wf', 'ENTITIES': 'both', 'ID': case_id,
                              'URI': f'not-wf/ext-sa/{suffix}.xml', 'SECTIONS': sections},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': kind, 'Key': key,
        'Expectation': expectation, 'Rationale': rationale,
        'RequiredCompanions': [{'Member': f'xmlconf/xmltest/not-wf/ext-sa/{suffix}.ent',
                                'Bytes': size, 'Sha256': companion_sha}],
        'AdditionalRules': [
            {'Kind': k, 'Key': rule, 'Expectation': exp, 'Rationale': reason +
             ' Static companion relevance only: no retrieval, parser execution or validation verdict; policy rejection and unread entities give no rule credit.'}
            for k, rule, exp, reason in links[1:]]
    }

# Original XML EOL witnesses: lexical links only; normalization is separate prose.
for suffix, sections, sha, key, rationale in (
    ('068', '2.11, 4.5', '70554ede2f457750980a032908c348ef1dec605a15edb76ba3c4d8a673be2566', '66',
     'The literal &#13; matches [66] CharRef inside the quoted EntityValue. Separately, sections 4.5 and 2.11 distinguish the resulting CR replacement character from physical input EOL: it is not normalized to LF.'),
    ('108', '2.11, 3.3.3', '75c81335a7a4bd62b1c56d50690b82b51cbfcb8996547144129d3008d013a62e', '10',
     'The quoted attribute value x&e;y matches [10] AttValue, including its Reference. Separately, the internal EntityValue contains actual physical CRLF, not a character reference: section 2.11 first normalizes it to one LF; section 3.3.3 recursively normalizes the entity replacement whitespace to a space, yielding x y.'),
    ('116', '2.11', 'ae776a7be0ccdfc140c350193f48211c8a9c29e20ced187e7ff2d9e840542078', '18',
     'The CDATA delimiters and intervening data match [18] CDSect. Separately, section 2.11 normalizes the physical CRLF inside the CDATA section to one LF; production satisfaction alone does not prove normalization.'),
):
    case_id = f'valid-sa-{suffix}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': f'xmlconf/xmltest/valid/sa/{suffix}.xml',
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': 'valid', 'ENTITIES': 'none', 'ID': case_id,
                              'URI': f'valid/sa/{suffix}.xml', 'SECTIONS': sections,
                              'OUTPUT': f'valid/sa/out/{suffix}.xml'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': 'production-satisfied', 'Rationale': rationale
    }
CURATED_PRODUCTIONS['valid-sa-068']['AdditionalRules'] = [{
    'Kind': 'production', 'Key': '9', 'Expectation': 'production-satisfied',
    'Rationale': 'The quoted entity value "&#13;" matches [9] EntityValue via Reference. This lexical judgment is separate from the CR replacement-text semantics of section 4.5 and physical EOL normalization in section 2.11.'
}]

# Original default declaration names only: URI-value judgments are separate prose,
# not invented registry rules or processor observations (NS10-ed3 sections 2 and 8).
for suffix, category, sha, value_judgment in (
    ('001', 'valid', 'c82dbe9e3b0c14d9da9c25184728788f57ef17277f0546ecd89106c1931a660f',
     'http://example.org/namespace is an absolute HTTP URI reference.'),
    ('002', 'valid', '7903ce7786c42f79f60e928b3209e108c0437aee925ea9087b649fffa83920a7',
     'zarquon://example.org/namespace has absolute URI-reference syntax with a fictitious/unregistered scheme; syntax does not require scheme registration or retrieval.'),
    ('003', 'valid', '3b21fb5fd926db91838d77b991f611acf5d625118168b982cf22cf24badb9ff8',
     'http://example.org/namespace#apples is an absolute URI reference with a fragment; section 2.2 does not prohibit that fragment.'),
    ('004', 'error', '6cc982131ac3ce84997b5359ad5410bb4f6cf820941f148aba93a84acba8ddcb',
     'namespaces/zaphod is a relative-path URI reference, deprecated but not prohibited by section 2.2.'),
    ('005', 'error', '88b32168a25d64933cde5d0e8e30f01ab1e5c6795f99637506063bdc5cee6a72',
     '#beeblebrox is a fragment-only same-document relative URI reference, deprecated but not prohibited by section 2.2.'),
    ('006', 'error', '2bfb967623cb35d22aa796498824d321d03178315fb1f9f9b253a9f0d73017ec',
     'The original iso-8859-1 declaration makes raw E9 U+00E9 in http://example.org/ros\u00e9. This IRI spelling is not an RFC3986 URI reference under section 2.1; no percent-encoding repair is applied.'),
):
    case_id = f'rmt-ns10-{suffix}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': f'xmlconf/eduni/namespaces/1.0/{suffix}.xml',
        'Catalog': 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'NS1.0', 'SECTIONS': '2',
                              'URI': f'{suffix}.xml', 'ID': case_id, 'TYPE': category},
        'Sha256': sha, 'Profile': 'NS10-ed3', 'Kind': 'production', 'Key': '3',
        'Expectation': 'production-satisfied',
        'Rationale': 'The lexical attribute name xmlns matches [3] DefaultAttName only. '
                     'Separately: ' + value_judgment +
                     ' Section 8 (Processor Conformance, following section 7 document conformance) does NOT REQUIRE processors to check namespace names for URI-reference syntax; no forced fatal error or acceptance is inferred.'
    }

# NE08 is an erratum citation, not [4]. NS10-ed3 section 7 distinguishes
# name contexts (042-044) from validity-only ID/IDREF tokens (045-046).
for suffix, sha, rationale in (
    ('042', '2ff7553efa457354141c5f61a7560112f22b528203ecd052d298da9eebfaa8e2',
     'Section 7 requires PI targets to match [4] NCName. The original prolog PI target a:b contains a colon; this PI is not in a DTD subset.'),
    ('043', '8adddafc4435c4303a3e0a6b823cc6aeffa9f6e1a4983a228f0a94ffb0734bc7',
     'Section 7 requires entity declaration names to match [4] NCName. The internal subset declares entity a:b; its colon violates NCName even though the entity is unused.'),
    ('044', '47555bc24bcb1b73f0c01d060614b4d994296ef9d225860ab8261748a7511ed2',
     'Section 7 requires notation declaration names to match [4] NCName. The internal subset declares NOTATION a:b, despite the misleading entity-name comment. SYSTEM "notation" is a literal, not evidence of retrieval.'),
    ('045', '185ed22b1d5adaf1c1e1d9ed9198e6af78fae94180b8e42aba74d2b2662e65ce',
     'Section 7 namespace validity requires the declared ID value to match [4] NCName. The value a:b is a legal XML Name but contains a colon; this is not a WFC claim.'),
    ('046', 'b2747ef9b0b31a7402a275553b2d64e759057eea8ece882b90c7f2b941c5f92d',
     'Section 7 namespace validity requires declared ID/IDREF values to match [4] NCName. The parent IDREF a:b points to the matching child ID a:b; both are legal XML Names but contain a colon. This is neither a WFC nor an undeclared-IDREF claim.'),
):
    case_id = f'rmt-ns10-{suffix}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': f'xmlconf/eduni/namespaces/1.0/{suffix}.xml',
        'Catalog': 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'NS1.0', 'SECTIONS': 'NE08',
                              'URI': f'{suffix}.xml', 'ID': case_id,
                              'TYPE': 'invalid' if suffix in ('045', '046') else 'not-wf'},
        'Sha256': sha, 'Profile': 'NS10-ed3', 'Kind': 'production', 'Key': '4',
        **({'RequiresValidation': True} if suffix in ('045', '046') else {}),
        'Expectation': 'production-violated', 'Rationale': rationale
    }


# Exact twelve original ZIP members reviewed against XML10-ed5 [23]; not P23 inference.
# Literal filename, original-byte hash, expectation and bounded syntax rationale.
XMLDECL_FIXTURES = (
    ('ibm23v01.xml', 'f581fdc268846625b3ed26e91823985732168be9b58205873a01838943e0220e', 'production-satisfied',
     'VersionInfo alone; EncodingDecl and SDDecl are optional.'),
    ('ibm23v02.xml', '28deeba2172c3900ca29cab09574d06a161923528c5f70109b39f14a79a05042', 'production-satisfied',
     'VersionInfo then EncodingDecl, no SDDecl, with permitted trailing S.'),
    ('ibm23v03.xml', 'b7f9c1b3fe422d96bcbef53f6628ea217df34126b4fedc2316b10b2c1d8f1529', 'production-satisfied',
     'VersionInfo then SDDecl, no EncodingDecl, with permitted trailing S.'),
    ('ibm23v04.xml', '0fc25fbcb5ff762a3db493859191ce7a026e96338b88347b00170c5634ec473c', 'production-satisfied',
     'VersionInfo alone with permitted trailing S before ?>.'),
    ('ibm23v05.xml', '4d8824191238ece8c97832e784c6ae4887ee5f95d4577ecdeaeaec63de662d4d', 'production-satisfied',
     'VersionInfo, EncodingDecl and SDDecl in order, immediately followed by ?>.'),
    ('ibm23v06.xml', '333af516f3da5b3be09fb8c0f0afd34cd4f20889de70ba7ef7759989bb11b73a', 'production-satisfied',
     'VersionInfo, EncodingDecl and SDDecl in order with permitted trailing S.'),
    ('ibm23n01.xml', '84d195eeafd22f9ef8dc437db0633141c9345d3408bca27ee0e84d67d23c1070', 'production-violated',
     'Required VersionInfo is absent; EncodingDecl cannot replace it.'),
    ('ibm23n02.xml', '5e40ffd98e5c001faa785181a65a11466c61e444d1a3f72d71651bb77f13512c', 'production-violated',
     'EncodingDecl precedes VersionInfo; XMLDecl requires VersionInfo first.'),
    ('ibm23n03.xml', '1437cb8d5d686fcdcc5ce2384266f285d529b1af49b3a268b75b7c3213a69af6', 'production-violated',
     'EncodingDecl and SDDecl precede VersionInfo, violating XMLDecl ordering.'),
    ('ibm23n04.xml', 'cc3742ea4ce6ac930db82f714c6774802dcd9864ce12303ac5e88624100cf617', 'production-violated',
     'Uppercase <?XML does not match the case-sensitive <?xml opener.'),
    ('ibm23n05.xml', '6d6808159c2e63f40fa3baa7deb987aa3afdcb7649f724e87c7086f2a9350e22', 'production-violated',
     'Declaration ends with > instead of the required ?>.'),
    ('ibm23n06.xml', 'ed922abc3d777f8a4c8d890044f679d70be74c5bbcec84e18ea9bbe3a05d75e3', 'production-violated',
     'Malformed prolog opener <!xml instead of <?xml; not a standalone or encoding problem.'),
)
for filename, sha, expectation, rationale in XMLDECL_FIXTURES:
    category = 'valid' if expectation == 'production-satisfied' else 'not-wf'
    uri = f'{category}/P23/{filename}'
    case_id = f'ibm-{category}-P23-{filename}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': {
            'URI': uri, 'TYPE': category, 'ID': case_id, 'ENTITIES': 'none',
            'SECTIONS': '2.8',
            **({'OUTPUT': f'valid/P23/out/{filename}'} if category == 'valid' else {})
        },
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '23',
        'Expectation': expectation, 'Rationale': rationale,
        # Internal subsets only; no external identifiers or entity references.
        'RequiredCompanions': []
    }
CURATED_PRODUCTIONS['ibm-not-wf-P23-ibm23n04.xml']['AdditionalRules'] = [{
    'Kind': 'production', 'Key': '17', 'Expectation': 'production-violated',
    'Rationale': 'PITarget excludes XML in every case combination; <?XML cannot be reinterpreted as a PI.'
}]

# Original IBM P24-P27: 23 exact catalog pins; local grammar is not runtime acceptance.
for production, suffix, sha, judgment, rationale, links in (
    ("24", "n01", "a437f7eb4a68b1a4ca1a628692d78b571547ecd4e212e353f9d7faf3527deb3f",
     "violated", "VersionInfo lacks the quoted VersionNum after Eq.", []),
    ("24", "n02", "b5948cb06ad647201630529ea9cfef29dd0ff4326820b261f5f259e1b5375bbf",
     "violated", "The required S before version is missing. xmlversion is a legal [17] PITarget (not the reserved xml), but the following = data lacks the separating S required by [16]; this is not a legal PI.", [["17","satisfied"],["16","violated"]]),
    ("24", "n03", "12c3db46c86503be71be1de58d7b366a239495b87568d4bc69fde76905942a9b",
     "violated", "Eq is absent between version and the quoted VersionNum.", []),
    ("24", "n04", "11ba46b58ca9cf5813253f91cfabf9572aeed2077110315668e5e009ce3e857a",
     "violated", "The quoted number precedes =version, reversing the required version Eq quoted-VersionNum order.", []),
    ("24", "n05", "ad610d97e86e3a5059ead8316c20f011d1ef357ed47aadb75bce742f856fd818",
     "violated", "The quoted number precedes Eq rather than following it.", []),
    ("24", "n06", "6447b1d3ccf2022eeb6b4b7ca60233e3b230defe3a16299454e3f0a154a2cd79",
     "violated", "Version has the wrong case for exact version.", []),
    ("24", "n07", "85028e83e1a8886c54f6485db6e2126ddd5023d81fdaf7dd75b58a64a03803cc",
     "violated", "versioN has the wrong case for exact version.", []),
    ("24", "n08", "704b6e20a97389636cb75c38437a87ec8787e1a34cdbaa583db2915bbbe7be24",
     "violated", "The opening single quote and closing double quote do not match.", []),
    ("24", "n09", "63c7906dd753ded0a0674cffed05f2c6077532e545c67cefa0f9ba952061c52a",
     "violated", "The opening single quote has no closing single quote.", []),
    ("25", "n01", "c5fc2797e49ec60964e675b2f885d3e11f18db723070339f1c5a9f656496ba99",
     "satisfied", "The first = alone matches [25] Eq. The second = cannot begin the required quoted VersionNum and breaks [24]; == is not consumed as one Eq.", [["24","violated"]]),
    ("25", "n02", "be9ac478d5176737cb9bfecd3dfa6ccf27c962beb00a2a3cd25a134437f08418",
     "violated", "The letters eq cannot replace the literal = in Eq.", [["24","violated"]]),
    ("26", "n01", "1ab5bf5b4744bd9cb9cc71414aa914e69308a6f4eecd38f5bd390d9575bdcd2e",
     "violated", "The entire _#1.0 fails XML10-ed5 [26], which requires exact 1. followed by one or more ASCII digits; both the leading underscore and # are outside that grammar. Removing only # would still leave _1.0, which does not match. This is a lexical failure, not a processor version-support verdict.", [["24","violated"]]),
    ("27", "n01", "fb25efad84f449addc49248553f957b562470210e275c9b49c265298b166a757",
     "violated", "The post-root <!ELEMENT cat EMPTY> is locally legal [45] with [46] EMPTY, but is neither Comment, PI nor S. A declaration cannot be post-root Misc under [1]; it does not install a declaration in the earlier internal subset.", [["45","satisfied"],["46","satisfied"],["1","violated"]]),
    ("24", "v01", "f581fdc268846625b3ed26e91823985732168be9b58205873a01838943e0220e",
     "satisfied", "S version Eq and single-quoted 1.0 match VersionInfo.", [["25","satisfied"],["26","satisfied"]]),
    ("24", "v02", "26be0a63c83865dc2c1883afec986cb61a063bf6206a84750dafcbc0acd61e84",
     "satisfied", "S version Eq and double-quoted 1.0 match VersionInfo.", [["25","satisfied"],["26","satisfied"]]),
    ("25", "v01", "f581fdc268846625b3ed26e91823985732168be9b58205873a01838943e0220e",
     "satisfied", "Eq is = with no surrounding S.", []),
    ("25", "v02", "5da5c94975f8e71c4fcff74d421d07fca9d792ef05a4c34aeef537096c63ee19",
     "satisfied", "Eq has S before = and none after.", []),
    ("25", "v03", "e70a75af8a6bde16662465a3f8d19bb23c5d95ff2fc27d377e7d64d5b3bef714",
     "satisfied", "Eq has S after = and none before.", []),
    ("25", "v04", "f9b3e753750a3720f13223646ccfd04d62c747bbe6273f9a61fd0d1621987ce8",
     "satisfied", "Eq has S on both sides of =.", []),
    ("26", "v01", "fbed4740930066ddfcd3348fb0b60e411c0b8f3259436dba221bd081bc0c5483",
     "satisfied", "1.0 matches exact 1. followed by digits. Lexical syntax is distinct from processor version-support policy.", []),
    ("27", "v01", "eb50f879fd242b1852b2dca287e3b4e45de2f51a370b1b62056e1ce159aeb85e",
     "satisfied", "The CRLF after <doc/> is S; the following comment matches [15] and is also Misc.", [["15","satisfied"]]),
    ("27", "v02", "0f71d32310cf9ebce248f37b52fc296d2742bab0ca1b1cac7ce94fbb4431a33a",
     "satisfied", "The post-root <?sound \"This is a PI in Misc ?> has legal target sound and separating S. The double quote is ordinary PI data, not a string delimiter needing a mate; ?> closes [16] PI.", [["16","satisfied"],["17","satisfied"]]),
    ("27", "v03", "4a973c636aa9257ddf34839dfd3b1b03f2e91c153f224765946d4dbf400f5e6e",
     "satisfied", "The final post-root CRLF supplies S Misc, normalized to LF under section 2.11; the text inside doc is element content, not Misc.", [["3","satisfied"]]),
):
    category = 'valid' if suffix.startswith('v') else 'not-wf'
    uri = f'{category}/P{production}/ibm{production}{suffix}.xml'
    case_id = f'ibm-{category}-P{production}-ibm{production}{suffix}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id, 'ENTITIES': 'none',
             'SECTIONS': '2.8'}
    if category == 'valid':
        attrs['OUTPUT'] = f'valid/P{production}/out/ibm{production}{suffix}.xml'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-' + judgment,
        # Every subset is internal; no external identifiers or entity references.
        'RequiredCompanions': [],
        'Rationale': rationale + ' Static original-byte review only; catalog outcome retained. No parser, validation, output-comparison, runtime or diagnostic-priority credit.',
        'AdditionalRules': [{'Kind': 'production', 'Key': key,
                             'Expectation': 'production-' + exp, 'Rationale': rationale}
                            for key, exp in links]
    }

# P03 originals: raw section 2.3 is not an exact production citation.
# Neither original TEST has OUTPUT, despite the archived v01 output member.
for filename, category, sha, key, expectation, rationale in (
    ('ibm03v01.xml', 'valid',
     '8bb41248ddfa811853c01117d84c53425c1cc587844dd7b474b8872603b9a05b',
     '3', 'production-satisfied',
     'Genuine S occurs after xml, before encoding and ?>, between DOCTYPE and book, '
     'before the internal subset, between ELEMENT, book and ANY, between subset declarations, '
     'and after PI target NAME_20-. That first ASCII space ends the target; '
     '_09-, _0D-, _0A- and This is a PI target are PI data, not target characters. '
     'Their labeled tab and line breaks are legal PI data, not additional required S separators. '
     'Section 2.11 normalizes physical CR CRLF to LF LF, and the lone CR after _0D- to LF; '
     'these physical CR bytes do not survive to match S as CR.'),
    ('ibm03n01.xml', 'not-wf',
     '025284ab684dbd2161581db63108e52edef47afdefb5e1adfaf4a73987c8d3b8',
     '42', 'production-violated',
     'The end tag is </book followed by ASCII space, U+3000, then >. '
     'The ASCII space already satisfies optional S; the extra U+3000 is not S '
     'and prevents ETag from matching its required > after S. U+3000 is legal '
     '[2] Char, including its separate occurrence inside the comment; this is '
     'a positional grammar violation, not an illegal scalar anywhere.'),
):
    uri = f'{category}/P03/{filename}'
    case_id = f'ibm-{category}-P03-{filename}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': category, 'ID': case_id,
                              'ENTITIES': 'none', 'SECTIONS': '2.3'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': expectation, 'Rationale': rationale
    }

# Explicit catalog categories: a satisfied subproduction does not imply TYPE=valid.
SYSTEMLITERAL_FIXTURES = (
    ('ibm11v01.xml', 'valid', 'none', '0ff9514d8ca5ffa4e2494f0280a68a197378840b53b17d4968ee56bf4bec84f7', 'production-satisfied',
     'Empty double-quoted SystemLiteral in an unreferenced entity declaration.'),
    ('ibm11v02.xml', 'valid', 'none', 'fded07b9f2f9e388672d73dfca148196829a1730ab218943a08797eeb40fc317', 'production-satisfied',
     'Empty single-quoted SystemLiteral in an unreferenced entity declaration.'),
    ('ibm11v03.xml', 'valid', 'parameter', 'e18a932ae91730ab8393218223941a1d40cd18ba47f14784fa44898e134fa3ec', 'production-satisfied',
     'Single-quoted student.dtd closes at the first matching quote.'),
    ('ibm11v04.xml', 'valid', 'parameter', '76e3b857af5f335be8cb504aeef4d9cf5c13881366fae5f4ac48391c32568a17', 'production-satisfied',
     'Double-quoted student.dtd closes at the first matching quote.'),
    ('ibm11n01.xml', 'not-wf', 'none', '8f0a1c85001340aa1a945ea4f25565782bdd2e913d21b868a6463f40707eb36b', 'production-satisfied',
     'The first matching double quote closes legal SystemLiteral "student"; the following .dtd is outside it.'),
    ('ibm11n02.xml', 'not-wf', 'none', 'd77744981c5644bcd21315b76c353e67c0550b029cccda4a3a3d964ab525484e', 'production-satisfied',
     "The first matching single quote closes legal SystemLiteral 'student'; the following .dtd is outside it."),
    ('ibm11n03.xml', 'not-wf', 'none', 'd2ad26ca93534445633cd8f79f7bab9b0a99b00ff27f4a5aa2f442652a5477e6', 'production-violated',
     'Opening double quote has no matching double quote through EOF.'),
    ('ibm11n04.xml', 'not-wf', 'none', '98154d42f01cf65e5c5614dd71dce1305226347a57316ba9c4d5fbe6ced7fc32', 'production-violated',
     'Opening single quote has no matching single quote through EOF.'),
)
for filename, category, entities, sha, expectation, rationale in SYSTEMLITERAL_FIXTURES:
    uri = f'{category}/P11/{filename}'
    case_id = f'ibm-{category}-P11-{filename}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': {
            'URI': uri, 'TYPE': category, 'ID': case_id, 'ENTITIES': entities,
            'SECTIONS': '2.3',
            **({'OUTPUT': f'valid/P11/out/{filename}'} if category == 'valid' else {})
        },
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '11',
        'Expectation': expectation, 'Rationale': rationale
    }
    CURATED_PRODUCTIONS[case_id]['RequiredCompanions'] = ([{
        'Member': 'xmlconf/ibm/valid/P11/student.dtd', 'Bytes': 79,
        'Sha256': '81189bc878dad0f5b3bb46926a95cf5d02efc3960d557672679ff2ddb328982c'
    }] if filename in ('ibm11v03.xml', 'ibm11v04.xml') else [])
for filename in ('ibm11n01.xml', 'ibm11n02.xml'):
    CURATED_PRODUCTIONS[f'ibm-not-wf-P11-{filename}']['AdditionalRules'] = [{
        'Kind': 'production', 'Key': '28', 'Expectation': 'production-violated',
        'Rationale': 'After the complete ExternalID, .dtd is not permitted by doctypedecl before the internal subset.'
    }]

# P12/P13 originals: PubidChar membership is not general XML Char legality.
# Public identifiers are literal text, not entity/character-reference syntax.
for production, suffix, sha, rationale in (
    ('12', 'v01', '60703f6e12a5e91f3e9726b97917fb435a2a01030489ebc3c3c0499ab7c6cee6',
     'PUBLIC "" "student.dtd" has an empty double-quoted PubidLiteral.'),
    ('12', 'v02', 'a895f1dd83810d0aa4e6397c48311862ab72bfc64542666db65c11935502c943',
     "PUBLIC '' 'student.dtd' has an empty single-quoted PubidLiteral."),
    ('12', 'v03', '345e784fec21d252abbb8a50a3a2e3918d118775c5be15ccada643611f0a2ccc',
     'PUBLIC "The big \' in it" "student.dtd" has an apostrophe inside a double-quoted PubidLiteral; [12] permits it.'),
    ('12', 'v04', '8523cc4d126705de9b3c70d21edb7c3135c43fa13809757d47ac38acf3bda55a',
     "PUBLIC 'The latest version' 'student.dtd' has no apostrophe inside its single-quoted PubidLiteral."),
    ('12', 'n01', '9979ee994839332d1c96dad8560afd1d2c2d8862ee2e93854c0c5f276f1373d1',
     'After PUBLIC the attempted double-quoted literal starts with two dots, backslash, info.dtd and >. The backslash is not [13] PubidChar; independently, no closing double quote occurs through EOF. This is not merely a quote-termination defect.'),
    ('12', 'n02', '92364c6eefbb11a9f418f43fa54d3208081a019022145d2bb6f32f8d7db4dc32',
     "After PUBLIC the attempted single-quoted literal contains two dots, backslash and info before the next apostrophe, followed by .dtd and another apostrophe. Backslash is not [13] PubidChar, so even the quote-delimited prefix is not a legal [12] PubidLiteral. The trailing .dtd also cannot supply the required S SystemLiteral in [75]."),
    ('12', 'n03', '50d82459c769f2068d23e082dda795121e730fb1b69f276d0656d4852b297717',
     'After PUBLIC the attempted single-quoted literal starts with two dots, backslash, info.dtd and >. Backslash is not [13] PubidChar; independently, no closing apostrophe occurs through EOF.'),
    ('13', 'v01', '8ae08a0345c03e6492c881dca5bf2b8983ff246d5ed1f98bb05a06db68ded533',
     'The complete double-quoted public identifier is "#x20 #xD #xA abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ -\'()+,./:=?;!*#@$_% ". The #x20 #xD #xA labels are literal ASCII, not character references or physical CR/LF. Every character is [13] PubidChar, including the apostrophe, exact punctuation sequence and final ASCII space before the closing quote. This is not coverage of actual CR/LF or digits 0 through 9 as a range. Public-identifier whitespace normalization (strip leading/trailing space and collapse runs) is distinct from this raw-byte match; no normalized identifier is asserted. The following system literal is "student.dtd".'),
    ('13', 'n01', '3b97da46bd9e94cf526338bc3de9701a84391a016bf365df1d22d3db84ccf589',
     'The complete attempted public identifier is "This is a {test} ". Both { and } are excluded from [13], not just the opening brace named by the comment. The following "student.dtd" is a separate legal [11] SystemLiteral.'),
    ('13', 'n02', '5a38efe3c7168840fdebb35280bf4368958e07ba8a05938ccbd04134c06a7655',
     'The complete attempted public identifier is "This is a test~. ". Tilde is excluded from [13]; the period and trailing space are permitted. The following "student.dtd" is a separate legal [11] SystemLiteral.'),
    ('13', 'n03', 'b306b99f5527653dc8c42abf78a3a4a39d60d7f8209218f6148e5b05aa83cc34',
     'The complete attempted public identifier is "This is a test á ". UTF-8 bytes C3 A1 encode U+00E1, legal [2] Char but not [13] PubidChar. This is not malformed UTF-8 or an illegal XML scalar. The following "student.dtd" is a separate legal [11] SystemLiteral.'),
):
    category = 'valid' if suffix.startswith('v') else 'not-wf'
    satisfied = category == 'valid'
    filename = f'ibm{production}{suffix}.xml'
    uri = f'{category}/P{production}/{filename}'
    case_id = f'ibm-{category}-P{production}-{filename}'
    expectation = 'production-satisfied' if satisfied else 'production-violated'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'parameter' if satisfied else 'none', 'SECTIONS': '2.3'}
    if satisfied:
        attrs['OUTPUT'] = f'valid/P{production}/out/{filename}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production, 'Expectation': expectation,
        'Rationale': rationale + ' Static original-byte relevance only; no resource retrieval, parser, validation, output-comparison or runtime credit.',
        'RequiredCompanions': [{
            'Member': f'xmlconf/ibm/valid/P{production}/student.dtd', 'Bytes': 79,
            'Sha256': '81189bc878dad0f5b3bb46926a95cf5d02efc3960d557672679ff2ddb328982c'
        }] if satisfied else [],
        'AdditionalRules': [{
            'Kind': 'production', 'Key': key, 'Expectation': exp,
            'Rationale': reason + ' Static lexical role only, not resolution or execution.'
        } for key, exp, reason in (
            ('13' if production == '12' else '12', expectation, rationale),
            ('75', expectation,
             'The PUBLIC alternative requires S PubidLiteral S SystemLiteral. The document type declaration supplies both literals.' if satisfied else
             'The PUBLIC alternative fails because its PubidLiteral is malformed, independently of any following system literal.'),
        ) if not (key == '13' and suffix in ('v01', 'v02'))]  # Empty literals have no PubidChar witness.
    }
    if satisfied or production == '13':
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'].append({
            'Kind': 'production', 'Key': '11', 'Expectation': 'production-satisfied',
            'Rationale': 'The separate student.dtd literal matches [11], double-quoted except in P12v02/v04 where it is single-quoted. This does not repair an invalid public identifier or authorize retrieval.'
        })
    # Malformed PUBLIC entity declarations do not authorize use of the orphan
    # not-wf/P13/student.dtd, even though its bytes equal the valid companions.


# IBM P14-P18: exact original catalog selections and lexical roles, not execution.
for production, suffix, sha, rationale in (
    ('14', 'n01', 'd98a417479fcd755b3ca2854bdaf11509f1ff79311a88beed5755f47d3c6209f',
     "The content contains raw ]]> outside CDATA, explicitly excluded by [14]; this is not a [21] CDATA closing delimiter in context."),
    ('14', 'n02', '08c57150e1f8d5d29cb666c0437984f41b7cc70ba4b02baceaa4b4057ec7dd43',
     "My name is Snow  is a legal [14] CharData prefix. The following < begins attempted markup <Man </student>, not CharData; the start-tag is malformed. [14] does not itself require < to be text."),
    ('14', 'n03', 'b20f2fc0699ccaa1a1ee95474df20b697b8706d66283690353ca5ea34ec5fea9',
     "My name is Snow is a legal [14] prefix. The following &Man lacks the semicolon required by [68] EntityRef; ampersand begins attempted reference syntax, not CharData."),
    ('15', 'n01', 'a7e6b60bb7e58a1254fe128331d60e2149af34e14c1633f433af0ebc10ddcb5a',
     "<!------> has six hyphens: after the exact opener <!-- and final -->, the body is --, forbidden by [15]. It is not the legal empty comment <!---->."),
    ('15', 'n02', 'f7c5a3882f16d89157d1ef561988b29b87e5f9c781a1debfb819c4d17b56b874',
     "<!-- Student's name -> has the correct opener but -> is not -->; no comment terminator follows through EOF, so the element-looking text remains in the unclosed comment."),
    ('15', 'n03', 'bdcddf8612c5bef356a58a447673f35e97a199d056b89f0795e381c1af3c5772',
     "<!- student file-1 --> lacks the second opening hyphen required by <!--. A later --> does not supply a legal comment opener."),
    ('15', 'n04', 'ffb284b47b5bcd1b2cb925112cd1c542c30d334c3615e919b8549ffc0d919289',
     "<!--student phone number 408-777-8888 has a legal opener and isolated body hyphens, but no --> through EOF; subsequent element-looking text does not close the comment."),
    ('16', 'n01', '9a63aae504c150efa07d7b2f5d1b81a3a37ebf0b27970aded0617a24b2ee7ec2',
     "<?MyInstruct This is ?> is locally a legal [16] PI ending at the first ?>. The remaining a test ?> is illegal non-Misc prolog text under [22]/[27], not forbidden data inside that already closed PI."),
    ('16', 'n02', '41af8ab43901740ec2c6cc6927d30e3b8f952fcd64ec5e4705b3b669220a65cd',
     "<??> lacks the mandatory [17] PITarget between <? and ?>; [16] is not satisfied."),
    ('16', 'n03', '9f5624dd9583017adda996e4c7f4db4c8e5f89c0789716bdc61aff1114e6a97c',
     "<?MyInstruct > has a legal target and S but > alone is not ?>; no PI terminator follows through EOF, including the element-looking text."),
    ('16', 'n04', '976581aa490dcf1e6baeba0b250fd7fb9946c04e70ad56719374f05eb04dc362',
     "<?MyInstruct followed by whitespace and element-looking text has no ?> through EOF; [16] requires that terminator."),
    ('17', 'n01', '96422ddfc29555a08857048fc0e85d2e0cbf347ecd08d29e9ec0ef3a184018d7',
     "XML is a legal [5] Name but is excluded by [17] PITarget's case-insensitive xml reservation."),
    ('17', 'n02', '4fdba9558fa84373e72df9e80b24ddf07e78cb4041079d00ac4cca07f494d473',
     "xML is a legal [5] Name but is excluded by [17] PITarget's case-insensitive xml reservation."),
    ('17', 'n03', 'd241096425a8a093f0732199ff0492d7ce63e9c7f08eb876f7054be24c1dae2a',
     "xml is a legal [5] Name but is excluded by [17] PITarget's case-insensitive xml reservation. At this post-doctype position it is not an XML declaration."),
    ('17', 'n04', '2ee1df2f6396dbf98f63daa8e265fab65705ee971469c83b5d5d3cf1dd221597',
     "xmL is a legal [5] Name but is excluded by [17] PITarget's case-insensitive xml reservation."),
    ('18', 'n01', '78a745c9653654799b819aaff7edfb959c0baeb6eb07736df710d9cfc451a29a',
     "There is no <![CDATA[ opener. <normal> is an actual ordinary child start-tag, not CDATA text; subsequent raw ]]> violates [14], and the child lacks its matching end-tag. [18] is contextual only: no CDSect begins, and ordinary text does not require one."),
    ('18', 'n02', '9f223d8d565384ed2576f2a5e6ebfbf1a6cf29a50344645d482571952cba03e1',
     "<![CDATA[ opens a CDSect but no ]]> follows through EOF. The apparent <normal> and </student> are swallowed as CDATA text, not child markup or a closing element tag; [18] lacks its required CDEnd."),
    ('14', 'v01', '3c20bdb8ce63683cb85a314f426f4061b88805807cb7c6e4e40faf1fea40daf3',
     "The student element has empty content. [14] permits the empty string, but this asserts no emitted text token."),
    ('14', 'v02', '1b96b40c774f5f50766df4243a6ed91b79c1656e8b9195de4d46bc79dd6f76db',
     "The content is exactly ' &#x0A; &#x09; &#x0D;&#x20;'. Three literal spaces are CharData; the four [66] CharRefs denote LF, tab, CR and space respectively; [43] permits Reference interleaved with CharData."),
    ('14', 'v03', '7180547537272947b09d4f7343393104eb0dc9f2b7384b3de33552faa225fa9b',
     "This is a test is legal [14] CharData, containing neither < nor & nor raw ]]>."),
    ('15', 'v01', '4fb187ed8345ff3d09dcf4e9092abd58caaa6ee9205804fa4a62bd63febb5186',
     "<!----> is exactly <!-- followed by -->, a legal empty [15] comment."),
    ('15', 'v02', '0f8c658b05863946cb51c7da27ef8fed3bb2c90c3d314d9ff45938e62707e292',
     "<!-- Student's name --> has exact delimiters and an apostrophe permitted in the comment body."),
    ('15', 'v03', '4bced414ebcb549abee64ebdf5c759eb9948bb25d5e3c3fd04e5d6e368c5474a',
     "<!-- student file-1 --> has exact delimiters and an isolated body hyphen followed by a non-hyphen, permitted by [15]."),
    ('15', 'v04', '81765075e219b841711b408bfc263d9b67eaa90f7d67c40d73bd63106f37a108',
     "<!--student phone number 408-398 (387)-4758 --> has exact delimiters and only isolated body hyphens, permitted by [15]."),
    ('16', 'v01', '9dec2947695b68f3b568c61331fee239a4dfa9153d795d2af863332aa4e33e57',
     "<?MyInstruct?> has a legal target and omits the optional S-and-data group entirely."),
    ('16', 'v02', '1f95d15dc5e7a3e42256ae7805603d584c53880efe45bd48506e7fe5a0275dde',
     "<?MyInstruct ?> includes S followed by empty data; the optional group is present, and Char* admits empty data."),
    ('16', 'v03', '40d5baf0d0ad546f11f7a91e1c2f4c26cb9b3793c233e1abe37763c7b3272271',
     "<?MyInstruct AVOID ? BEFORE > IN PI ?> has separate ? and > in its data, not the forbidden adjacent ?> sequence; only the final ?> terminates it."),
    ('17', 'v01', '090b189122aa5011954d793848fbf85952930e26632f3bc1421722e9f43248e7',
     "MyInstruct matches [5] Name and is not a case variant of xml, satisfying [17]."),
    ('18', 'v01', 'fc5ddfa1fc80109253c8d142bb8e3b6b9fd3ab8e6084d36b58c49e4e3d39ae41',
     "<![CDATA[This is <normal> text]]> has CDStart, CData and CDEnd under [18]. <normal> is text inside CDATA, not an element; surrounding ordinary text does not require CDATA."),
):
    category = 'valid' if suffix.startswith('v') else 'not-wf'
    uri = f'{category}/P{production}/ibm{production}{suffix}.xml'
    case_id = f'ibm-{category}-P{production}-ibm{production}{suffix}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id, 'ENTITIES': 'none',
             'SECTIONS': {'14': '2.4', '15': '2.5', '16': '2.6', '17': '2.6', '18': '2.7'}[production]}
    if category == 'valid':
        attrs['OUTPUT'] = f'valid/P{production}/out/ibm{production}{suffix}.xml'
    # A local match is not a whole-document success; absent CDStart is contextual.
    expectation = ('production-satisfied' if category == 'valid' or
                   (production, suffix) in (('14', 'n02'), ('14', 'n03'), ('16', 'n01'))
                   else 'production-violated')
    if (production, suffix) == ('18', 'n01'):
        expectation = 'production-context'
    if production == '17':
        links = [('5', 'production-satisfied')]
    else:
        links = {
            ('14', 'n02'): [('40', 'production-violated')],
            ('14', 'n03'): [('68', 'production-violated')],
            ('14', 'v02'): [('66', 'production-satisfied'), ('43', 'production-satisfied')],
            ('16', 'n01'): [('22', 'production-violated')],
            ('18', 'n01'): [('14', 'production-violated')],
        }.get((production, suffix), [])
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production, 'Expectation': expectation,
        'RequiredCompanions': [],
        'Rationale': rationale + ' Static original-byte review only; catalog outcome retained. No parser, validation, output-comparison, token-emission or diagnostic-priority/location credit.',
        'AdditionalRules': [{'Kind': 'production', 'Key': key, 'Expectation': exp,
                             'Rationale': rationale}
                            for key, exp in links]
    }


# Original IBM P19-P22: 21 cataloged cases; local syntax is not prolog placement.
for production, suffix, sha, judgment, rationale, links in (
    ("19","n01","2e049371f1b44085fac79b098c716dab87b3cb5218bd4897cdc124b20b5fffc1","violated","Lowercase <![cdata[ is not exact CDStart.",[]),
    ("19","n02","eaa5194dd9dc2d479813df6f06bc0dc38abbf0ea24b926b04bf8879aa73c8530","violated","<![[CDATA[ has an extra [ and is not CDStart.",[]),
    ("19","n03","f45971efc5d0862c883cb774e7a8956ed29dcf2c93cf0560493787c41949ae44","violated","<?[CDATA[ is not CDStart; after <?, [ cannot begin a Name, so PITarget and PI also fail.",[["17","violated"],["16","violated"]]),
    ("20","n01","e5abadf3a672cd61a0a07e082a710b4e964058965d2673ffbf2decde83ee260e","satisfied","The first ]]> closes a locally complete section. Its actual [20] CData is the legal text '<testing>This is ', not the entire intended sample. The remainder is outside CDATA; this is not a forbidden terminator consumed within the actual body.",[["18","satisfied"],["19","satisfied"],["21","satisfied"]]),
    ("21","n01","44f6c84accfd2206f91bd0433290d41f7f6a57bfbb7cfe262f27d613994022a5","violated","The attempted ]> lacks one ]; the opener <![[CDATA[ also fails [19], so no actual section begins.",[["19","violated"]]),
    ("21","n02","973eb407efcee7161dcbd637e5c21e6e51fd84bbf26941b0f9eb2a7ac3227ba6","satisfied","The ]]]> suffix contains the exact legal closing substring ]]> preceded by ]. The lowercase <![cdata[ opener fails [19], so this is a local delimiter match, not an actual section or a malformed CDEnd.",[["19","violated"]]),
    ("21","n03","f9ee1f610568942b90d7b323ac0f8b59883347d54fb64dad0f387ad155da176c","violated","The exact CDStart is followed by ])>, not CDEnd; no ]]> occurs through EOF. Apparent student markup remains text in the unterminated section.",[["19","satisfied"],["18","violated"]]),
    ("22","n01","0b7c9fda1d0fe502547e87236269c34dddc198df7f78a458b157bd31046c4576","violated","The doctype precedes the XMLDecl; the explanatory comment follows the root, not the prolog.",[["23","satisfied"]]),
    ("22","n02","06110d2d5e9e0f57372f5b3f2162876ef177f50d782a7583cdcaf34973e11eef","violated","A comment and CRLF precede XMLDecl, then doctype follows.",[["23","satisfied"]]),
    ("22","n03","200c3e75c69682a8734cea4a68c518f774bca9e478e697604f3e2bb32b5aba15","violated","Comment, doctype, comment, then XMLDecl is the actual order, with intervening CRLF.",[["23","satisfied"]]),
    ("19","v01","87943030b00d72320daed495b433af2e151719fcc4539c8e046de028f42382fc","satisfied","Inside student, <![CDATA[This is a test]]> has exact CDStart, legal body and CDEnd.",[["18","satisfied"]]),
    ("20","v01","b4c4854b6f106336e2c0bf238c5e51986c8b592f5d676c0d0b06b975e2af1d3b","satisfied","Inside student, <![CDATA[]]> has empty CData, permitted by Char*.",[["18","satisfied"]]),
    ("20","v02","6cab2305b6e85a51fb9ba3c98576d88c9620268d77154d1ac294ca18d3acc777","satisfied","Inside student, <testing>This is a test</testing> is legal CDATA body text, not child markup; it contains no ]]>.",[["18","satisfied"]]),
    ("21","v01","2421198426bd92c456d6001ecaa98843946579b9801d821ac8dabc1346f2dc23","satisfied","Inside student, <![CDATA[This is a test]]> ends with exact CDEnd.",[["18","satisfied"]]),
    ("22","v01","ec5c51c481e95f778a4e2ff37736335d4959b6e6a326846f340d6d74d12a3b45","satisfied","XMLDecl, CRLF, doctype, CRLF; no comments.",[]),
    ("22","v02","f6f036fd8b997f44a3ef64f684fa1c19aa7addeb1873f21f3f18c0346fff5d56","satisfied","Doctype then CRLF; no XMLDecl or comments.",[]),
    ("22","v03","c6cdf0b4152de793e721eabff3188befad32ebd33506fd0674a72a2793044f2a","satisfied","Doctype then comment, separated and followed by CRLF; no XMLDecl.",[]),
    ("22","v04","b88fd8b2972fa7b2ffa84fca48751a5c1e7f59426fea53822c67f8f5ccf050be","satisfied","Comment then doctype, separated and followed by CRLF; no XMLDecl.",[]),
    ("22","v05","f2445a01159c37f31eaeafde31802d41f6d209b930526cb82f60992cf4d8975a","satisfied","XMLDecl, comment, doctype, with separating and final CRLF.",[]),
    ("22","v06","37add7f08397d7f1e680ec8e039bbc031565e07b1e5da18abed4da5c8204d364","satisfied","XMLDecl, doctype, comment, with separating and final CRLF.",[]),
    ("22","v07","25f5fa3435daa3fe3a30574ca72ecf5bc5ded0641a793c90c7d242bef07c4480","satisfied","XMLDecl, comment, doctype, comment, with separating and final CRLF.",[]),
):
    category = 'valid' if suffix.startswith('v') else 'not-wf'
    uri = f'{category}/P{production}/ibm{production}{suffix}.xml'
    case_id = f'ibm-{category}-P{production}-ibm{production}{suffix}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id, 'ENTITIES': 'none',
             'SECTIONS': '2.8' if production == '22' else '2.7'}
    if category == 'valid':
        attrs['OUTPUT'] = f'valid/P{production}/out/ibm{production}{suffix}.xml'
    if category == 'valid' and production == '22':
        rationale += ' The separating CRLF is whitespace Misc, including in originals with no comment.'
        links = [('27', 'satisfied')]
    if category == 'not-wf' and production != '22':
        rationale += ' The attempted CDATA construct is after the doctype and before student, outside element content; even a locally complete CDSect is not Misc allowed by [22].'
        links = links + [['22', 'violated']]
    if category == 'not-wf' and production == '22':
        rationale += ' XMLDecl is lexically well spelled under [23], but misplaced: [22] permits it only initially, not after Misc or doctype. It is not Misc or an ordinary PI.'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-' + judgment,
        # All subsets are internal; no external identifiers or entity references.
        'RequiredCompanions': [],
        'Rationale': rationale + ' Static original-byte review only; catalog outcome retained. No parser, validator, output-comparison, runtime or diagnostic-priority credit.',
        'AdditionalRules': [{'Kind': 'production', 'Key': key,
                             'Expectation': 'production-' + exp, 'Rationale': rationale}
                            for key, exp in links]
    }

# P41 originals: lexical Attribute syntax is distinct from WFC/VC semantics.
for suffix, category, sha, rationale, judgments in (
    ('n01', 'not-wf', '36adbe45e0d72f4bee1bda0ee04ce9fac7c513d47c9324dabdf650928afcc9ce',
     '= "any" has no Name before Eq.', ()),
    ('n02', 'not-wf', 'cb2ca75c3d6f775d3ca9d4189927f59ac52cb239651d20dff1bac9b088bf5e12',
     'attr1"any" lacks Eq between Name and AttValue.', ()),
    ('n03', 'not-wf', '2182c1b207c0d50ee74d598087467f50e580020e29870a48ca45f8ea89a39414',
     'attr1= has no AttValue before the tag closes.', ()),
    ('n04', 'not-wf', 'ce941f1ae7f0deeee2cc9c86179fe68d51a599e4ed14d83b0661eda5dc941008',
     '"any" lacks both Name and Eq.', ()),
    ('n05', 'not-wf', 'cf069d351c1b8a098d80c874275ac45000e99936a2561f3effbb460271ba144a',
     'attr1 lacks both Eq and AttValue.', ()),
    ('n06', 'not-wf', 'afb8db652b7f35db3f8cf96d7eb74a28d91787932a5c97d81e1b4c658981b8c9',
     '= lacks both Name and AttValue.', ()),
    ('n07', 'not-wf', '7ae89ecf66eddc3df87c89ec1a6f0341a36787c5b2706d9c2ca75f8779ed5fb3',
     'attr1"any"= places AttValue before Eq, not Name Eq AttValue.', ()),
    ('n08', 'not-wf', 'e26e285d7667240e09d3bd931bac89e2558fe0df4330566181d203589ae047a9',
     '"any"=attr1 places AttValue first and Name last.', ()),
    ('n09', 'not-wf', 'c012a72ba286cccf329ccc9de0bc1411859dd696b7eed8e0763556c0940e4bf9',
     '=attr1"any" places Eq before Name.', ()),
    ('n10', 'not-wf', '2f929cbd2fa3aa9870469305b414a6b773009049d115a23d0affbc97f43e2a05',
     'attr1="&aExternal;" matches Name Eq AttValue lexically.', (
         ('WFC', 'NoExternalRefs', 'constraint-violated',
          'The internal subset declares aExternal SYSTEM "ibm41n10.ent"; the attribute directly references this external entity. Its declaration suffices; reading the external bytes is unnecessary.'),)),
    ('n11', 'not-wf', '9c0599cc2fd1a50ea56af230f451ee8b58d765f655af149f5451c44dbbedaf31',
     'attr1="&aIndirect;" matches Name Eq AttValue lexically.', (
         ('WFC', 'NoExternalRefs', 'constraint-violated',
          'The internal aIndirect replacement references aExternal, declared SYSTEM "ibm41n11.ent". This indirect external reference is prohibited without needing external bytes.'),)),
    ('n12', 'not-wf', '5d5ad60493a2d29113f32b34422267e398e664df0d784e863ca9f56ecf1e51cb',
     'attr1="&aImage;" matches Name Eq AttValue lexically.', (
         ('WFC', 'textent', 'constraint-violated',
          'aImage is declared SYSTEM "image.jpg" NDATA JPGformat: an unparsed entity cannot be referenced by EntityRef. No image or notation retrieval is needed.'),
         ('WFC', 'NoExternalRefs', 'constraint-violated',
          'The same attribute directly references the external unparsed aImage; external entity references are forbidden in attribute values, independently of Parsed Entity.'))),
    ('n13', 'not-wf', '54f210ae00452bc735d3fe1f299e989576dc853fb28bd8660b2f43106a8d4730',
     'attr1="&withlt;" matches Name Eq AttValue lexically.', (
         ('WFC', 'CleanAttrVals', 'constraint-violated',
          'withlt has replacement text have <lessthan> inside, containing literal <. The attribute references it directly; the &lt; in document content is only explanatory text, not this replacement.'),)),
    ('n14', 'not-wf', 'c1d03b365605b702e3a8b22fca19668d3af46110a22736c4c6c2043cd7c41295',
     'attr1="&aIndirect;" matches Name Eq AttValue lexically.', (
         ('WFC', 'CleanAttrVals', 'constraint-violated',
          'aIndirect references withlt, whose replacement contains literal < in have <lessthan> inside. This is an indirect prohibited replacement, not an escaped lt reference in the attribute.'),)),
    ('i01', 'invalid', '89274c4517f80faa8d682edccaf97fcec8c44e91aa528d651cc57fc54d4fd90b',
     'All three explicit b attributes match Name Eq AttValue.', (
         ('VC', 'ValueType', 'constraint-violated',
          'b@attr1="value1" has no attribute declaration. attr2="def" is in its enumeration and attr3="fixed" equals its fixed CDATA default; the undeclared attribute is the Attribute Value Type violation.'),)),
    ('i02', 'invalid', '5ea5b876cd6d114bb7f4a20980debbd4f74a6f830710ac9732707a3d316f43d4',
     'All three explicit b attributes match Name Eq AttValue.', (
         ('VC', 'ValueType', 'constraint-satisfied',
          'All b attributes are declared; value1 and shoudbefixed are legal CDATA, and abc is in the attr2 enumeration. The fixed-value mismatch is a separate VC.'),
         ('VC', 'FixedAttr', 'constraint-violated',
          'Explicit b@attr3="shoudbefixed" differs from #FIXED "fixed"; this is not omission of a fixed attribute. root (PCDATA|b)* is a children model with element name PCDATA, not mixed #PCDATA. Its actual b child and inter-element whitespace fit that model; hypothetical character data or undeclared PCDATA instances are not present.'))),
    ('v01', 'valid', '79ca225d6f0bd1fdd396b24527a35802dae5dd3f56abb454f144753560a412f7',
     'All explicit b attributes match Name Eq AttValue.', (
         ('VC', 'ValueType', 'constraint-satisfied',
          'attr1="value1" and attr3="fixed" are declared CDATA; attr2="def" is in its declared enumeration.'),
         ('VC', 'RequiredAttr', 'constraint-satisfied',
          'The required attr1 is explicitly present.'),
         ('VC', 'FixedAttr', 'constraint-satisfied',
          'Explicit attr3="fixed" equals the fixed default.'))),
):
    filename = f'ibm41{suffix}.xml'
    uri = f'{category}/P41/{filename}'
    case_id = f'ibm-{category}-P41-{filename}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': category, 'ID': case_id,
                              'ENTITIES': 'none', 'SECTIONS': '3.1',
                              **({'OUTPUT': f'{category}/P41/out/{filename}'}
                                 if category != 'not-wf' else {})},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '41',
        'Expectation': 'production-violated' if suffix in (
            'n01', 'n02', 'n03', 'n04', 'n05', 'n06', 'n07', 'n08', 'n09') else 'production-satisfied',
        'Rationale': rationale,
        'AdditionalRules': [{'Kind': kind, 'Key': key, 'Expectation': expectation,
                             'Rationale': reason}
                            for kind, key, expectation, reason in judgments]
    }


# XMLTEST ENTITIES=none reference family: original-byte, source-only adjudication.
# Raw catalog citations are retained, not treated as lexical or constraint verdicts.
for attrs, sha, key, expectation, rationale, links in (
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-009","URI":"not-wf/sa/009.xml","SECTIONS":"4.1 [66]"}, "68b2748cad92109ef134c347b84c1ad91c3d8e597a6a2591ded240d305da1509", "66",
     "production-violated",
     "Content has a nondigit decimal character-reference body; [66] fails. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-022","URI":"not-wf/sa/022.xml","SECTIONS":"4.1 [66]"}, "a2652935d45608256ac6f25a8f8f67e18cd82d06566d1f6ce9a4b3cb988a054d", "66",
     "production-violated",
     "The attribute character-reference candidate lacks its required semicolon and contains a colon after the digits; [66] fails. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-052","URI":"not-wf/sa/052.xml","SECTIONS":"4.1 [66]"}, "78c642e5d8f7b38e9148660418526f62ce8dbaf379244b0df5d8da7659a15c49", "66",
     "production-satisfied",
     "The decimal space reference is lexically [66], but occurs before the root. A reference is not whitespace Misc even when its denoted character is a space. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["production","22","production-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-093","URI":"not-wf/sa/093.xml","SECTIONS":"4.1 [66]"}, "1d71dc1dd949716d129eda6592938959de4a90078b4a1b88f911bf5918941ddd", "66",
     "production-violated",
     "The hexadecimal introducer uses uppercase X, not the lowercase x required by [66]. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-179","URI":"not-wf/sa/179.xml","SECTIONS":"4.1 [66]"}, "0bf2dad428950cd834b511540d879aaf87e31f27cee23525f95836be63f06a99", "66",
     "production-satisfied",
     "The decimal quote reference inside EntityValue matches [66]; its denoted quote cannot close the physical EntityValue delimiter. The closing literal quote is absent. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["production","9","production-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-007","URI":"not-wf/sa/007.xml","SECTIONS":"4.1 [68]"}, "2f053291c4dbd62e64ea13677df2116170bf19c248f3531e1f51f8483e3e4e64", "68",
     "production-violated",
     "The content ampersand/name candidate has whitespace instead of the required immediate semicolon. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-010","URI":"not-wf/sa/010.xml","SECTIONS":"4.1 [68]"}, "186f2857ea33d09d2e77104c4c00751b3c5c7029fcc7c1e19aaa99f5c5b8aaca", "68",
     "production-violated",
     "The bare content ampersand is followed by whitespace, not Name and semicolon. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-071","URI":"not-wf/sa/071.xml","SECTIONS":"4.1 [68]"}, "6db1bb6c5a7115971fda003a8488fce80e34131199aaa57d802ec49928d92b2e", "68",
     "production-satisfied",
     "The content EntityRef is lexically complete. Static declaration dependencies violate No Recursion; syntax satisfaction is not replacement-text acceptance. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["WFC","norecursion","constraint-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-075","URI":"not-wf/sa/075.xml","SECTIONS":"4.1 [68]"}, "186f7fc21248c4bb9199f975fcb891c60950f2a70a61dd6ae0c34928bfcbb521", "68",
     "production-satisfied",
     "The explicit attribute EntityRef is lexically complete. Static declaration dependencies violate No Recursion, independently of lexical AttValue syntax. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["WFC","norecursion","constraint-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-079","URI":"not-wf/sa/079.xml","SECTIONS":"4.1 [68]"}, "54d1d1d752f013c3b70eb3f853494d4c35ee062d572f866a52c40a36c26a4c14", "68",
     "production-satisfied",
     "The ordinary attribute default EntityRef is lexically complete. Static declaration dependencies violate No Recursion; this is not a fixed-default VC. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["WFC","norecursion","constraint-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-080","URI":"not-wf/sa/080.xml","SECTIONS":"4.1 [68]"}, "cc066d4bab6984b46d540ed40661f5eb2ecf0776655cbb300b61b414d2f3a3b9", "68",
     "production-satisfied",
     "The fixed attribute default EntityRef is lexically complete. Static declaration dependencies violate No Recursion; an omitted explicit attribute is not a Fixed Attribute Default mismatch. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["WFC","norecursion","constraint-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-110","URI":"not-wf/sa/110.xml","SECTIONS":"4.1 [68]"}, "37ec8241cf30e8acebb25cdb1a52f4115e9742efcae4a3d41eacd98484aa19d4", "68",
     "production-satisfied",
     "The declared empty entity reference follows the root. It matches [68] but is not trailing Misc, regardless of empty replacement text. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["production","1","production-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-118","URI":"not-wf/sa/118.xml","SECTIONS":"4.1 [68]"}, "9aea31403e3805a5e5a780655459cd74384928b38451366d7ad075de01482a4a", "68",
     "production-violated",
     "The first content ampersand is followed by another ampersand rather than Name. The later complete reference cannot repair the first reference token. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-121","URI":"not-wf/sa/121.xml","SECTIONS":"4.1 [68]"}, "c23b647320c0f828399641405b1df6ac6bb48fd57341d871e2b11478900022fc", "70",
     "production-violated",
     "The internal general entity declaration uses a token beginning with # where Name is required. There is no EntityRef occurrence to judge under the raw [68] citation. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-163","URI":"not-wf/sa/163.xml","SECTIONS":"4.1 [69]"}, "e27901a4a489f0a2478d745dbcf8ff71fee0ff9f594a804c650a9aad6fc343ac", "69",
     "production-satisfied",
     "The complete parameter reference occurs after the doctype, before the root, outside the DTD. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["WFC","indtd","constraint-violated"],["production","22","production-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-164","URI":"not-wf/sa/164.xml","SECTIONS":"4.1 [69]"}, "9f99b22778ce3310c0e22d653fd3730c581bb414ffa721007bff8d22fd80e00f", "69",
     "production-satisfied",
     "The complete parameter reference occurs after the internal-subset closing bracket but before the doctype closing delimiter. It is not a DeclSep within the internal subset. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["production","28","production-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-103","URI":"not-wf/sa/103.xml","SECTIONS":"4.3.2"}, "70e28a0290ec38b705fddc8d1371eb375866b6a040eed38a9bc3ae5e12180b63", "43",
     "production-violated",
     "Under section 4.5 the internal replacement contains an unclosed start-tag. Section 4.3.2 requires the referenced internal general entity replacement to match content independently; [78] is for external entities. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-104","URI":"not-wf/sa/104.xml","SECTIONS":"4.3.2"}, "866fd29002aabd78b7614e077568a23ae171fa0c3fbd60786fcbdd78852c7380", "43",
     "production-violated",
     "The internal replacement has an unclosed start-tag. The end-tag in the document entity cannot balance it across the entity boundary (section 4.3.2). Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-116","URI":"not-wf/sa/116.xml","SECTIONS":"4.3.2"}, "cd5a8329d1d4ac27e3bb77588ad4da6a5da206074d96e696c8b65c57c4ef6cd2", "43",
     "production-violated",
     "After section 4.5 character-reference processing the internal replacement ends in an incomplete character reference. Document-entity characters cannot complete its token across the boundary. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-117","URI":"not-wf/sa/117.xml","SECTIONS":"4.3.2"}, "be002621e37449e070d6c7a1f5a05d166ab242a3c821a6454f732128a290f807", "43",
     "production-violated",
     "The internal replacement is a lone ampersand after section 4.5 processing, not complete content. Following document text cannot complete a reference across the entity boundary. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-119","URI":"not-wf/sa/119.xml","SECTIONS":"4.3.2"}, "9dd11149f0c7d13e74ff975b2f9efd769c312d326fe7e96737105d9b55be0dcf", "43",
     "production-violated",
     "The internal replacement is a lone ampersand after section 4.5 processing. The following document-entity reference-like text cannot supply its missing token across the boundary. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-153","URI":"not-wf/sa/153.xml","SECTIONS":"4.3.2"}, "9f76141ec7d712a695448c4b9ded122f6ee5357cfe637d7f43bcaeacb82105aa", "43",
     "production-violated",
     "The referenced internal replacement contains a TextDecl-shaped construct with reserved PI target xml. Internal general entities have content, not the optional external TextDecl of [78]. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", [["production","17","production-violated"]]),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-181","URI":"not-wf/sa/181.xml","SECTIONS":"4.3.2"}, "774bec9cb6a7cf2d4073ea2375016baa5f890173b33414459d680652f39ad132", "43",
     "production-violated",
     "The internal replacement begins but does not close a CDATA section. The document-entity closing delimiter cannot complete the section across the entity boundary. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"not-wf","ENTITIES":"none","ID":"not-wf-sa-182","URI":"not-wf/sa/182.xml","SECTIONS":"4.3.2"}, "9fedc2f57ecb4096c8d5d669450f8eb43cbf81d89e45b5b79e521d8a1055279c", "43",
     "production-violated",
     "The internal replacement begins but does not close a comment. The document-entity closing delimiter cannot complete the comment across the entity boundary. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"valid","ENTITIES":"none","ID":"valid-sa-060","URI":"valid/sa/060.xml","SECTIONS":"4.1 [66]","OUTPUT":"valid/sa/out/060.xml"}, "8cd9b925091421aa3541699474f23dd0f93261abf570592d5584b8940fd6d620", "66",
     "production-satisfied",
     "The decimal LF reference in content matches [66] and denotes a legal XML Char. Catalog-selected historical OUTPUT identity only: 18 bytes, SHA-256 35fb09cfdca447a7b99018e49c32a12cee683abd79e08acdb11c903fa561aa55. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"valid","ENTITIES":"none","ID":"valid-sa-061","URI":"valid/sa/061.xml","SECTIONS":"4.1 [66]","OUTPUT":"valid/sa/out/061.xml"}, "6839d2006b461c57745fb5428b2d79c8d8a4009db38767244569451e3010bf05", "66",
     "production-satisfied",
     "The decimal reference in content denotes U+00A3, a legal XML Char. Catalog-selected historical OUTPUT identity only: 13 bytes, SHA-256 25ed7b2f0fae37af47392145b0a9497b3b6bbfcebdbeac8fe98c3a5223f6187a. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"valid","ENTITIES":"none","ID":"valid-sa-062","URI":"valid/sa/062.xml","SECTIONS":"4.1 [66]","OUTPUT":"valid/sa/out/062.xml"}, "17c0964b48d0b81965e07d5d98b74d1c8363337ba89a7641ea7272809748925e", "66",
     "production-satisfied",
     "The lowercase-x hexadecimal references in content denote legal Thai characters; adjacent literal UTF-8 text is not part of the references. Catalog-selected historical OUTPUT identity only: 26 bytes, SHA-256 ae9b20a442f4a01973c6c6e7d3999b2ef56b834aabc835981bcc38497e8eebf0. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"valid","ENTITIES":"none","ID":"valid-sa-064","URI":"valid/sa/064.xml","SECTIONS":"4.1 [66]","OUTPUT":"valid/sa/out/064.xml"}, "62905d8d94c5a7d48823915cecb2a0cba8fbe89fce37cafc3efb106203a194f0", "66",
     "production-satisfied",
     "The two hexadecimal references in content denote U+10000 and U+10FFFD, both legal XML Char values. Catalog-selected historical OUTPUT identity only: 19 bytes, SHA-256 69132115e729a3811b51cad1d934aae826e7212b7b5aad007a6b4860f3aa2ac3. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"valid","ENTITIES":"none","ID":"valid-sa-066","URI":"valid/sa/066.xml","SECTIONS":"4.1 [66]","OUTPUT":"valid/sa/out/066.xml"}, "fc550db3464a5c51b45162368720f560df8cb756019d0b52884c98beecb3c3b6", "66",
     "production-satisfied",
     "The decimal quote reference occurs in an internal EntityValue. The explicit attribute refers to that entity; the resulting quote is data, not an attribute delimiter. Catalog-selected historical OUTPUT identity only: 23 bytes, SHA-256 eb81748949e5466146120787d6932a8443857fc6bd00c92d72f7e1c0461b0edd. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"valid","ENTITIES":"none","ID":"valid-sa-067","URI":"valid/sa/067.xml","SECTIONS":"4.1 [66]","OUTPUT":"valid/sa/out/067.xml"}, "b5210ed6fbad8439af0e5a7d514ca5ddc21f5d31e4be38fa3a7a7d85adb7f4f9", "66",
     "production-satisfied",
     "The decimal CR reference in content matches [66]. Its denoted CR is not a physical input line ending subject to section 2.11 normalization. Catalog-selected historical OUTPUT identity only: 16 bytes, SHA-256 886ba8cce2d9afa8079bc756d14203ef9486cfec6ada9dbfeaf58c34380b9844. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
    ({"TYPE":"valid","ENTITIES":"none","ID":"valid-sa-089","URI":"valid/sa/089.xml","SECTIONS":"4.1 [66]","OUTPUT":"valid/sa/out/089.xml"}, "86e26104dabd435f92dc91431cbedc15474327f3a5c3b8652c8a61351acbe5ca", "66",
     "production-satisfied",
     "All three hexadecimal references occur inside the internal EntityValue and denote legal XML Char values, including U+10FFFF. The content occurrence is an EntityRef, not a CharRef. Catalog-selected historical OUTPUT identity only: 23 bytes, SHA-256 fcfd181234831987a5f20803633cf9fcec1ab5e45d3121614a6b26be874994fe. Internal subset or no DTD only; no external companions required. Static source relevance only; no parser, validation, diagnostic-order, output-comparison or runtime verdict; original catalog outcome retained.", []),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/xmltest/' + attrs['URI'],
        'Catalog': 'xmlconf/xmltest/xmltest.xml', 'CatalogAttributes': attrs,
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': expectation, 'Rationale': rationale, 'RequiredCompanions': [],
        'AdditionalRules': [{'Kind': kind, 'Key': rule, 'Expectation': result,
                             'Rationale': rationale}
                            for kind, rule, result in links]
    }


# Remaining default-applicable OASIS section-3 originals. Strict UTF-8 byte review;
# no external companions or catalog-selected OUTPUT exist in this finite group.
for attrs, sha, key, expectation, rationale, links in (
    ({"TYPE":"valid","SECTIONS":"3.1 [43] [44]","ID":"o-p28pass1","URI":"p28pass1.xml"}, 'c935df5e46ba9d54d2922d71ef556f043d93a673ca4a2ac9a979fa2023ec6c26', '44',
     'production-satisfied',
     "The original doc empty-element tag satisfies [44] and is a complete [39] element. The internal declaration is EMPTY; empty content also satisfies [43].", []),
    ({"TYPE":"valid","SECTIONS":"3.2 [45]","ID":"o-p45pass1","URI":"p45pass1.xml"}, 'd1bfc0af59de574374b368dbfe273194f73f085254726aee1492faea1ebae6c2', '45',
     'production-satisfied',
     "The doc and a ANY declarations and c text-only declaration have exact ELEMENT keywords, Names, required S and contentspec.", []),
    ({"TYPE":"valid","SECTIONS":"3.2 3.2.1 3.2.2 [45] [46] [47] [51]","ID":"o-p46pass1","URI":"p46pass1.xml"}, '9be953fe0fe228d29044ff14dfa1073bdc99b7f32f023cbf2c7a813fc41241ca', '46',
     'production-satisfied',
     "ANY, EMPTY, text-only Mixed with *, and the parenthesized a,b children sequence are permitted contentspec alternatives.", []),
    ({"TYPE":"valid","SECTIONS":"3.2 3.2.1 [45] [46] [47] ","ID":"o-p47pass1","URI":"p47pass1.xml"}, 'c28bac719a8af308b6cbebb72773ddba6a5a2d9d7223dde4f4420bfaed42c37d', '47',
     'production-satisfied',
     "The declarations use parenthesized choices and sequences with adjacent ?, * and + occurrence indicators.", []),
    ({"TYPE":"valid","SECTIONS":"3.2 3.2.1 [45] [46] [47]","ID":"o-p48pass1","URI":"p48pass1.xml"}, '939a6ead004926458c8ffe660bc26eb17f1e4fdf6dc7386102833c7fd099e943', '48',
     'production-satisfied',
     "Name particles and nested choice/sequence particles have permitted adjacent occurrence suffixes.", []),
    ({"TYPE":"valid","SECTIONS":"3.2 3.2.1 [45] [46] [47]","ID":"o-p49pass1","URI":"p49pass1.xml"}, '0fbaf705698ac94bdba2bc1cb7069783c7da17052d6cf11aec84c600a87dc3b8', '49',
     'production-satisfied',
     "The doc? group is a one-particle sequence, not a [49] choice; the other groups use bars and permitted particles.", []),
    ({"TYPE":"valid","SECTIONS":"3.2 3.2.1 [45] [46] [47]","ID":"o-p50pass1","URI":"p50pass1.xml"}, '049249d2c2aad808c19a48d0cf18995afbeb9e8678da4a1177b4d8eeb4070724', '50',
     'production-satisfied',
     "The doc? group is a one-particle sequence; the other groups use commas and permitted particles.", []),
    ({"TYPE":"valid","SECTIONS":"3.2.2 [51]","ID":"o-p51pass1","URI":"p51pass1.xml"}, 'bc4f8480b4ada50d426807c54471b1e7908e1806e9eeaae1cfc731dce1e78681', '51',
     'production-satisfied',
     "Text-only Mixed, named Mixed alternatives with trailing *, and the permitted text-only form with * all satisfy [51].", []),
    ({"TYPE":"valid","SECTIONS":"3.3 [52]","ID":"o-p52pass1","URI":"p52pass1.xml"}, 'f960857adda7329d4e728c28da01ec3eab8bc13a49965efabc649a38d55cfade', '52',
     'production-satisfied',
     "Empty ATTLIST declarations and repeated ATTLIST/attribute declarations are legal grammar. The first att2 default remains binding; the later #REQUIRED does not replace it.", []),
    ({"TYPE":"valid","SECTIONS":"3.3 [53]","ID":"o-p53pass1","URI":"p53pass1.xml"}, '59681309cb2f4a9f70f516cbc2f3c90042434fff0f6ec89f64ad577bdbad7a50', '53',
     'production-satisfied',
     "The doc attribute definition has Name, CDATA AttType, #IMPLIED DefaultDecl and required separating S.", []),
    ({"TYPE":"valid","SECTIONS":"3.3.1 [54]","ID":"o-p54pass1","URI":"p54pass1.xml"}, '300427d1c37473928a675e237fff77df09c28b59e9a125a9d2c46fc5f645b179', '54',
     'production-satisfied',
     "The actual types CDATA, NMTOKENS and the a|b enumeration are the three AttType alternatives.", []),
    ({"TYPE":"valid","SECTIONS":"3.3.1 [55]","ID":"o-p55pass1","URI":"p55pass1.xml"}, '59681309cb2f4a9f70f516cbc2f3c90042434fff0f6ec89f64ad577bdbad7a50', '55',
     'production-satisfied',
     "The actual CDATA keyword satisfies StringType.", []),
    ({"TYPE":"valid","SECTIONS":"3.3.1 [56]","ID":"o-p56pass1","URI":"p56pass1.xml"}, '2ea9e60b0a546b4d071c95831bfc370922db86fc975993affbc8842807cd604c', '56',
     'production-satisfied',
     "All seven TokenizedType keywords are spelled exactly; no explicit tokenized value occurs, so no normalized-value production judgment is inferred.", []),
    ({"TYPE":"valid","SECTIONS":"3.3.1 [57]","ID":"o-p57pass1","URI":"p57pass1.xml"}, 'e4f8ba96bf577bfa9864c5b9a4b9fd4661ab8fc8510603c8b376699104547203', '57',
     'production-satisfied',
     "The ordinary a|b enumeration and the NOTATION a|b list are both EnumeratedType alternatives; the system literals in the notation declarations are inert.", []),
    ({"TYPE":"valid","SECTIONS":"3.3.1 [58]","ID":"o-p58pass1","URI":"p58pass1.xml"}, '2c23581f4463b95d082cb7b1f1cdccd2cc21e4da67c11221ee46493fd5c611f6', '58',
     'production-satisfied',
     "NOTATION lists have required S, parentheses and one or more bar-separated Names; both notations are declared.", []),
    ({"TYPE":"valid","SECTIONS":"3.3.1 [59]","ID":"o-p59pass1","URI":"p59pass1.xml"}, '34c051f68aaf5e25b41de50824415e9606559fd12ac0f3a8e242816bb6289224', '59',
     'production-satisfied',
     "The singleton a and spaced a|b lists are legal Enumeration forms with Nmtokens.", []),
    ({"TYPE":"valid","SECTIONS":"3.3.2 [60]","ID":"o-p60pass1","URI":"p60pass1.xml"}, '26067e90012a0cea6b5c84fdeda1bb3617b37c14652e61a4d1b28ae3dee055e2', '60',
     'production-satisfied',
     "#REQUIRED, #IMPLIED, #FIXED followed by a quoted value, and a bare quoted default all satisfy DefaultDecl; the explicit c value equals its fixed default.", []),
    ({"TYPE":"invalid","SECTIONS":"3 3.1 [39] [44]","ID":"o-p39pass1","URI":"p39pass1.xml"}, '630890f1ac4752b019e13c1f559d9f8f8e4be89e9f74f43dde4da95843030219', '39',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3 3.1 [39] [43]","ID":"o-p39pass2","URI":"p39pass2.xml"}, '49cc3206b6c7e7580b4e1653b1f709199cb5901f3b9b8f86249f189990c95d18', '39',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [40]","ID":"o-p40pass1","URI":"p40pass1.xml"}, 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191', '40',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [40]","ID":"o-p40pass2","URI":"p40pass2.xml"}, '9b2d732a1ba1069304dd6370155cb46a3e463834be658e7db7318e74da21023f', '40',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [40] [41]","ID":"o-p40pass3","URI":"p40pass3.xml"}, '5c958c884d6bb82a5fafd8bf3182b896308dee85afa6b6a1f01429873e2d2140', '40',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [40]","ID":"o-p40pass4","URI":"p40pass4.xml"}, 'cc59b60cf7dcdb1b2267f94e94e1630ca92abcee8e8e8e5a3db972f0f019044a', '40',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [41]","ID":"o-p41pass1","URI":"p41pass1.xml"}, '5c958c884d6bb82a5fafd8bf3182b896308dee85afa6b6a1f01429873e2d2140', '41',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [41]","ID":"o-p41pass2","URI":"p41pass2.xml"}, '1252f9408a51df1c199dd4075cb6c7c281f2fef7dbc044b6b30a7c3705a80c87', '41',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [42]","ID":"o-p42pass1","URI":"p42pass1.xml"}, 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191', '42',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [42]","ID":"o-p42pass2","URI":"p42pass2.xml"}, '4ae9896cdce1070fee0072cbce3c175a7cb49ba83dc15439d29e9cdecd4b7464', '42',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [44]","ID":"o-p44pass1","URI":"p44pass1.xml"}, '630890f1ac4752b019e13c1f559d9f8f8e4be89e9f74f43dde4da95843030219', '44',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [44]","ID":"o-p44pass2","URI":"p44pass2.xml"}, 'b23fbb1ecf3edd727debb3169a0478bb18e1e9a8ce6f7c3a932b7f7f94f67887', '44',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [44]","ID":"o-p44pass3","URI":"p44pass3.xml"}, 'b46c8f8eb003eb9e5f50e3bef3a70ee794d62d5e5b3d25251f6a0809f39ba44b', '44',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [44]","ID":"o-p44pass4","URI":"p44pass4.xml"}, 'f58f9364d86a003fca7ace76a84908edc0ccada84b4b35cd8cedce8092fa6bd4', '44',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.1 [44]","ID":"o-p44pass5","URI":"p44pass5.xml"}, '427259736efeafe73139564ad7737e02b218bf23aab24d21fad643889d81b755', '44',
     'production-satisfied',
     "The original has no DTD: doc is undeclared, violating Element Valid independently of the locally complete element/tag/attribute syntax. Catalog invalid is not a lexical failure.", [["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"invalid","SECTIONS":"3.3.1 [58] [59] Errata [E2]","ID":"o-e2","URI":"e2.xml"}, 'eaa996d8eaacb33e3f8b5c40b10e04ab92f1ce676aa431e78b88a6165e91d729', '59',
     'production-satisfied',
     "The one|two|two list lexically satisfies Enumeration. Repeated two violates No Duplicate Tokens. The actual root is e1, not declared el: it also violates Root Element Type and Element Valid, independent of the duplicate token.", [["VC","NoDuplicateTokens","constraint-violated"],["VC","vc-roottype","constraint-violated"],["VC","elementvalid","constraint-violated"]]),
    ({"TYPE":"not-wf","SECTIONS":"3 [39]","ID":"o-p39fail1","URI":"p39fail1.xml"}, '5f8d6d0b687b38b93d56f900d23c0c5f5cc5bd5798e409f767ccf5f49faaeea6', '39',
     'production-violated',
     "EOF before the required ETag.", []),
    ({"TYPE":"not-wf","SECTIONS":"3 [39]","ID":"o-p39fail2","URI":"p39fail2.xml"}, 'd48438b354103816afab2468bcd069394051b1ff2e74783429d30838becaa1dc', '39',
     'production-satisfied',
     "The local doc/a pair has complete STag, content and ETag syntax but unequal names; the remaining doc end-tag is also outside the root. Local [39] syntax is not the name-equality WFC.", [["WFC","GIMatch","constraint-violated"],["production","1","production-violated"]]),
    ({"TYPE":"not-wf","SECTIONS":"3 [39]","ID":"o-p39fail3","URI":"p39fail3.xml"}, 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855', '39',
     'production-violated',
     "The original is empty: no element exists.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [40]","ID":"o-p40fail1","URI":"p40fail1.xml"}, '09248fc8c184f55caf4bd81acd76ff9bea2cd52fd70563f00ae6e578deb48108', '40',
     'production-violated',
     "Adjacent attributes lack required separating S.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [40]","ID":"o-p40fail2","URI":"p40fail2.xml"}, '31be9dcee4afb5c0c3b7530bc6739dee2a8a4f0fe5d021d4436cb29c14e526ad', '40',
     'production-violated',
     "A digit cannot start the element Name.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [40]","ID":"o-p40fail3","URI":"p40fail3.xml"}, '1003af9cca27455d3a76b128055ed9cadea460c78a103c8189b79ecc1c6a330a', '40',
     'production-violated',
     "A digit cannot start the start-tag Name; the later legal end-tag does not repair it.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [40]","ID":"o-p40fail4","URI":"p40fail4.xml"}, '0fb1b8b6530a4b12b97375b30b3d27464350f57d8b82fac5557c65a8291adc5b', '40',
     'production-violated',
     "S immediately after < is forbidden.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [41]","ID":"o-p41fail1","URI":"p41fail1.xml"}, '7f00ce48d12abd8a13a7ae8d9f2b62f1b74fcf329f7f49e05d76c75073acfa11', '41',
     'production-violated',
     "The explicit attribute value is unquoted; independently the ELEMENT declaration wrongly contains an attribute definition.", [["production","45","production-violated"]]),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [41]","ID":"o-p41fail2","URI":"p41fail2.xml"}, '858e575540d81fc30cdca74e1a60eb7f4cd1282754e8de86081ff9603a04c6df', '41',
     'production-violated',
     "The bare val lacks Eq and AttValue; independently the ELEMENT declaration wrongly contains an attribute definition.", [["production","45","production-violated"]]),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [41]","ID":"o-p41fail3","URI":"p41fail3.xml"}, '39ff73b6b34697743b4dd44082410cf14e0fced60fb9a0743767331eb1084067', '41',
     'production-violated',
     "Eq is missing between attribute Name and quoted AttValue.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [42]","ID":"o-p42fail1","URI":"p42fail1.xml"}, 'e56eb633dd351fad9dbf6a4c61812f4d99f8958c49c1f46c23db0ad988f139ef', '42',
     'production-violated',
     "S immediately after </ is forbidden.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [42]","ID":"o-p42fail2","URI":"p42fail2.xml"}, '964b918211c5cbf9b2e7bd0b07e398ef75ed54a34c33319cddcaa634bb8685fb', '42',
     'production-violated',
     "The end-tag has / before >, not optional S.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [42]","ID":"o-p42fail3","URI":"p42fail3.xml"}, '0f6e590693f73ccaee64bb3b42ceb0cf3fec9f841459e60ebd981ba81f15753f', '42',
     'production-violated',
     "No </ opener or terminating > exists; this is not an ETag.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [43]","ID":"o-p43fail1","URI":"p43fail1.xml"}, 'b57308a45df525e4f14f6fa7662d1005db38749fea1b37264e526d054a978620', '43',
     'production-violated',
     "An ENTITY declaration cannot occur as content, although its local GEDecl spelling is legal.", [["production","71","production-satisfied"]]),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [43]","ID":"o-p43fail2","URI":"p43fail2.xml"}, '9b6b64d3a1114a32bcd0071abfa2d7f0d692d3f05e072ded314f5d49260942bc', '43',
     'production-violated',
     "IGNORE conditional sections are not content alternatives.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [43]","ID":"o-p43fail3","URI":"p43fail3.xml"}, 'ba403e2b6b60c0822628fe362dd15d46bf5a28310c72e9af9ef4b7009615bb2c', '43',
     'production-violated',
     "INCLUDE conditional sections are not content alternatives.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [44]","ID":"o-p44fail1","URI":"p44fail1.xml"}, 'f4ba8ae977abdeb10fdda91f7f3edd08145942acff706a4363bd737b15256ccb', '44',
     'production-violated',
     "S immediately after < is forbidden.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [44]","ID":"o-p44fail2","URI":"p44fail2.xml"}, 'a5b8f4fe280878d356671552ded8ecaf505eced67f7e34aa709448232e0b4569', '44',
     'production-violated',
     "S splits the required /> delimiter.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [44]","ID":"o-p44fail3","URI":"p44fail3.xml"}, '5b4e7f9e7717aadc62b327e030914622e31bb0d18460f1ffda531897d02c670f', '44',
     'production-violated',
     "The SGML-style comment spelling is not an Attribute or legal empty-tag tail.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [44]","ID":"o-p44fail4","URI":"p44fail4.xml"}, '6f524b087d407dfeeea797720e0e16e73d7e837532b0bce501d32a0e85b2b73b', '44',
     'production-violated',
     "Adjacent attributes lack required separating S.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.1 [44]","ID":"o-p44fail5","URI":"p44fail5.xml"}, 'b13ba2a83aa5ce2c907e4cc5b517b02c7b0de505efe9598209546191dff492e0', '44',
     'production-satisfied',
     "Both attributes are lexically legal but the same raw name att occurs twice.", [["WFC","uniqattspec","constraint-violated"]]),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [45]","ID":"o-p45fail1","URI":"p45fail1.xml"}, '9ce3fd71c51391d3e051aeb867214d334f3ca5f98bbadddd01ab6af3ddc9951f', '45',
     'production-violated',
     "The declaration keyword is wrongly lowercase.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [45]","ID":"o-p45fail2","URI":"p45fail2.xml"}, '741f28406bec19a3ed45c3cdd4e287189c90cc710f41e418bfc98e1ce580e4b7', '45',
     'production-violated',
     "Required S between Name and contentspec is absent.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [45]","ID":"o-p45fail3","URI":"p45fail3.xml"}, 'c8b7924b9bb7a9d1eda0c8eb9389342ffa88e536e9a1e5b21939a3edb5f1161c', '45',
     'production-violated',
     "A parenthesized group cannot supply the declaration Name.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [45]","ID":"o-p45fail4","URI":"p45fail4.xml"}, '8eb5e9e38a20db5b5c854335894bfde3aa7e0af57b5f5bf6c500228216ab0fbb', '45',
     'production-violated',
     "SGML-style comment text cannot follow contentspec before >.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [46]","ID":"o-p46fail1","URI":"p46fail1.xml"}, 'ed928343dc05eaed592705916845c5bf52b4316cfacfe44c15807cd6eb40c71e', '46',
     'production-violated',
     "#EMPTY is not EMPTY, Mixed or children.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [46]","ID":"o-p46fail2","URI":"p46fail2.xml"}, 'd8f90614b5b9f2873c527c4e622b5f7a518a7122ffa5f2c160781420ed6841c1', '46',
     'production-violated',
     "The SGML inclusion tail is not part of contentspec.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [46]","ID":"o-p46fail3","URI":"p46fail3.xml"}, '3aa29442a1d28eae83b3040f04c6baff2e5ddc79e37b11cdb909a18ca2b73834', '46',
     'production-violated',
     "The SGML exclusion tail is not part of contentspec.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [46]","ID":"o-p46fail4","URI":"p46fail4.xml"}, '8672c9e2bdba655350939aa895d5d3ba55f4c5afb215c47be28a36cace234652', '46',
     'production-violated',
     "S separates the occurrence suffix from its group.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [46]","ID":"o-p46fail5","URI":"p46fail5.xml"}, '4fad7409963f6bf0bcd22af8b1a74ba4780a3d11c174093b2ffcbe04c00a070f', '46',
     'production-violated',
     "Adjacent Mixed and children groups cannot form one contentspec.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2 [46]","ID":"o-p46fail6","URI":"p46fail6.xml"}, '9070d28c1b555ed8432aee5855b9ea822a66076ebfd70fa0c2e78219e93434bd', '46',
     'production-violated',
     "EMPTY cannot be followed by a child group.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.1 [47]","ID":"o-p47fail1","URI":"p47fail1.xml"}, '37441bc9ef3b08ff22a779271bd3d60181333010115d3ad541c93dd7cf3e981b', '47',
     'production-violated',
     "Comma and bar separators are mixed at one group level.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.1 [47]","ID":"o-p47fail2","URI":"p47fail2.xml"}, '8cb513a5175b2155a90a7ab70c5411ce53c8563bdcf6316741761923f5ff7521', '47',
     'production-violated',
     "The minus suffix is not an occurrence indicator.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.1 [47]","ID":"o-p47fail3","URI":"p47fail3.xml"}, '964fa5e75472d538ec6d2bf050bef1d4eb178a5e3b337126fd119288cd16621e', '47',
     'production-violated',
     "The occurrence indicator precedes its group.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.1 [47]","ID":"o-p47fail4","URI":"p47fail4.xml"}, '937bbe178d18fa0c84750e1a89bb9e9dc7bbcde5185994e9bdf50f8ec8c563cd', '47',
     'production-violated',
     "S separates the occurrence indicator from its group.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.1 [48]","ID":"o-p48fail1","URI":"p48fail1.xml"}, 'bb96c2bf35b4654cb2e6af4f1103a81ac804a7c7e901c12ca983ecc9108a1d66', '48',
     'production-violated',
     "S separates the Name particle from its occurrence suffix.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.1 [48]","ID":"o-p48fail2","URI":"p48fail2.xml"}, '6de0a82b1eabb79bd062b4ede87f616bd6031b052735aa1ebacb8a128683ec9d', '48',
     'production-violated',
     "S separates the nested group from its occurrence suffix.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.1 [49]","ID":"o-p49fail1","URI":"p49fail1.xml"}, '80c9b746d5b2f2ce34e6488a277778115802316aa671101f1a271560ed184c58', '49',
     'production-violated',
     "Comma occurs at the same level as choice bars; additionally the declaration and internal subset are unclosed.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.1 [50]","ID":"o-p50fail1","URI":"p50fail1.xml"}, '8762344bbf2f4ab0a06551f7587e4a3bd93ef06aed69431abdbe0839b69c330f', '50',
     'production-violated',
     "Bar occurs at the same level as sequence commas; additionally the declaration and internal subset are unclosed.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.2 [51]","ID":"o-p51fail1","URI":"p51fail1.xml"}, '8a6553ac4eb7c886eaadfa54dd9ce9bf1bd522ddc6097a9ae088c3da7cd0a4e3', '51',
     'production-violated',
     "The text-only Mixed form does not admit ?.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.2 [51]","ID":"o-p51fail2","URI":"p51fail2.xml"}, 'fb3783827f841dc9247e44980eaf23ee1e1ef3c222f5ca22b64608cd57c05aeb', '51',
     'production-violated',
     "The text-only Mixed form does not admit +.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.2 [51]","ID":"o-p51fail3","URI":"p51fail3.xml"}, 'a668598a00d7af41d36ce2a64eb5c0b5bbdb99e78e51e4a6c90f2ae1cf5f4562', '51',
     'production-violated',
     "#PCDATA must be first, not after doc.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.2 [51]","ID":"o-p51fail4","URI":"p51fail4.xml"}, 'bc4bba888b530539de2ba0af0b5256faaac0f076cb2cb789749e8a878d97f138', '51',
     'production-violated',
     "Mixed with a named alternative must end in *, not ?.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.2 [51]","ID":"o-p51fail5","URI":"p51fail5.xml"}, 'a3c9806ea96a6ef92c418680e63af35b52ee8751dd452e9e5c37ff8db7667d21', '51',
     'production-violated',
     "Comma cannot separate Mixed alternatives.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.2 [51]","ID":"o-p51fail6","URI":"p51fail6.xml"}, '0a70a08236845cc03c03ad3822b41b4e09fb8d8f49b4bda733d90684692f10c6', '51',
     'production-violated',
     "Mixed requires bars, not commas.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.2.2 [51]","ID":"o-p51fail7","URI":"p51fail7.xml"}, '3b509b4d1fd8f7156e4ed4fecc1157e653952d1538c5661adb2fdacc1b39fbfc', '51',
     'production-violated',
     "A parenthesized choice cannot substitute for a Name in Mixed.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3 [52]","ID":"o-p52fail1","URI":"p52fail1.xml"}, '491977b14cbcb204e02630ab40b274d7df56ab71d73deeed462888fe791b7b15', '52',
     'production-violated',
     "The ATTLIST declaration lacks its element Name.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3 [52]","ID":"o-p52fail2","URI":"p52fail2.xml"}, '899ebb42f8bd7b18f464b4b77a070c1371cbba8d5946beb7972421a128615682', '52',
     'production-violated',
     "The ATTLIST declaration lacks required S and element Name.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3 [53]","ID":"o-p53fail1","URI":"p53fail1.xml"}, 'f71829540efcd4160a07f9879209cfd1e9c0ee87b93eeb1b0a1d9317bc628d4a', '53',
     'production-violated',
     "Required S between AttType and DefaultDecl is absent.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3 [53]","ID":"o-p53fail2","URI":"p53fail2.xml"}, 'cf6d510c9992b1b50d20bf293c2128a7517437fa71e587db1133afe954b1c4f7', '53',
     'production-violated',
     "Required S between attribute Name and AttType is absent.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3 [53]","ID":"o-p53fail3","URI":"p53fail3.xml"}, '0909020b001f011ac786e0bd8449eba2d8746ee0e9470e9f4ed2ec54a54794c0', '53',
     'production-violated',
     "AttType is absent.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3 [53]","ID":"o-p53fail4","URI":"p53fail4.xml"}, '5aefefbb9544256c5463dd4455ad0169acd6b5acd430c51722795856e235c486', '53',
     'production-violated',
     "DefaultDecl is absent.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3 [53]","ID":"o-p53fail5","URI":"p53fail5.xml"}, '4cfc287b57771757092ced2692a99a70413c34593207d8d027a088aa73a60283', '53',
     'production-violated',
     "The attribute Name is absent; a group cannot supply it.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [54]","ID":"o-p54fail1","URI":"p54fail1.xml"}, '0f0a1c49e84c6da5d0c0bba0bde155349015f134717b826cfb3ac64d8d289aa8', '54',
     'production-violated',
     "DUNNO is no AttType alternative.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [55]","ID":"o-p55fail1","URI":"p55fail1.xml"}, '01a835d0dccda8014daa54bf1fe18de68fc83bfe3ec81d71f6efe10a0641b3a5', '55',
     'production-violated',
     "StringType requires exact uppercase CDATA.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [56]","ID":"o-p56fail1","URI":"p56fail1.xml"}, '33d7a7654291d72c09a792eabdcecaaa667177d17af4fa710c29cadaefd7074c', '56',
     'production-violated',
     "IDS is no TokenizedType keyword.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [56]","ID":"o-p56fail2","URI":"p56fail2.xml"}, '86a3c7b83ac46aa344736ad62f390ac03d01a28cf163e03117e9f5830099d30c', '56',
     'production-violated',
     "NUMBER is no TokenizedType keyword.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [56]","ID":"o-p56fail3","URI":"p56fail3.xml"}, '1bd2633fa5a7549ef87854ed1cb5ce50ae560ff548b5a27417a40e6d08f40e94', '56',
     'production-violated',
     "NAME is no TokenizedType keyword.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [56]","ID":"o-p56fail4","URI":"p56fail4.xml"}, '80d79c0f220763cce1dd6482fb296f4c6a100ef12bf77cc2c21d820927b19b80', '56',
     'production-violated',
     "ENTITYS is no TokenizedType keyword.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [56]","ID":"o-p56fail5","URI":"p56fail5.xml"}, '51629b9cb5936ec984421d0a163e65b5edeb1e0f317038d9c062f25adebcaefa', '56',
     'production-violated',
     "Lowercase id is no TokenizedType keyword.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [57]","ID":"o-p57fail1","URI":"p57fail1.xml"}, '02164690cca965d690577229589416de21dd005b6b2989be68757607a7bcd8db', '53',
     'production-violated',
     "NMTOKEN is a legal TokenizedType, not an EnumeratedType; the extra group after it prevents completion of AttDef.", [["production","56","production-satisfied"]]),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [58]","ID":"o-p58fail1","URI":"p58fail1.xml"}, '66097bba40a1a5c3ce0244637ea56f58750b94c1ee9dcfbef2ce8f2716820699', '58',
     'production-violated',
     "NotationType requires at least one Name.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [58]","ID":"o-p58fail2","URI":"p58fail2.xml"}, 'f90c1565e8076028b4ce3050bb48b81ec9c72571bb508b2cbc01f3b32b850c7a', '58',
     'production-violated',
     "NotationType alternatives require bars, not commas.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [58]","ID":"o-p58fail3","URI":"p58fail3.xml"}, '77e45bafde87d51151f0eb56e997c17d92bc33076dec0de64cb993e1a52f7118', '58',
     'production-violated',
     "The second notation name begins with a digit; the later NotationDecl has the same Name defect.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [58]","ID":"o-p58fail4","URI":"p58fail4.xml"}, '6c82483678d75f74ece8d22c2fc46c7fc246d7d2489b9ab28d28640275aafc4c', '58',
     'production-violated',
     "NotationType requires exact uppercase NOTATION.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [58]","ID":"o-p58fail5","URI":"p58fail5.xml"}, '4af8fb3fde9c254033f28e82ea6f441b179633c3a1c7433412910572e38775a1', '58',
     'production-violated',
     "Required S after NOTATION is absent.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [58]","ID":"o-p58fail6","URI":"p58fail6.xml"}, '5b89be9fa2f5d1046832cc2c53952d16ab2899c3416b8c0121c6f1244d58aacc', '58',
     'production-violated',
     "NotationType requires parentheses.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [58]","ID":"o-p58fail7","URI":"p58fail7.xml"}, 'b9bc10330002300fb9c55fb4d88503e007fc6ce695f6e27204383d4fca634bff', '58',
     'production-violated',
     "A quoted literal is not the required parenthesized Name list.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [58]","ID":"o-p58fail8","URI":"p58fail8.xml"}, 'c52a54f0945921c98d6183d76d732574923eb6c9c65e3616af1bb15c90b0feb0', '58',
     'production-violated',
     "Quoted literals are not Names inside NotationType.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [59]","ID":"o-p59fail1","URI":"p59fail1.xml"}, '8f1857acd2c8478a2f4666469ae39a92a3d43dac5c5709f183b7d17f170a39f0', '59',
     'production-violated',
     "Enumeration requires at least one Nmtoken.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [59]","ID":"o-p59fail2","URI":"p59fail2.xml"}, '6be1c3c75754201b105139c52d134129a15679f6fc7ca4d487bb5a14fd3933fe', '59',
     'production-violated',
     "Enumeration alternatives require bars, not commas.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.1 [59]","ID":"o-p59fail3","URI":"p59fail3.xml"}, 'f2e852d17b77d287f79752534949722cb3e95a2c0d2298a19cf3e6fdda35e486', '59',
     'production-violated',
     "Quoted literals are not Nmtokens.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.2 [60]","ID":"o-p60fail1","URI":"p60fail1.xml"}, 'f2bdae0dc8a8f241b8337de2b1a9d3393e0d7e48d62c9bf63e20b1630f19f14e', '60',
     'production-violated',
     "DefaultDecl keywords are case-sensitive.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.2 [60]","ID":"o-p60fail2","URI":"p60fail2.xml"}, '449b2604aa7dbfeffb4e6f229faf8557860cf82d9ebdaa4f0c4f639be316e72f', '60',
     'production-violated',
     "Required S after #FIXED is absent.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.2 [60]","ID":"o-p60fail3","URI":"p60fail3.xml"}, 'aa6bb4b0eafb4523e027c1621c310c027ce707811d4f39caf3ce280355275937', '53',
     'production-violated',
     "The local #REQUIRED matches DefaultDecl, but an extra quoted literal prevents AttDef completion.", [["production","60","production-satisfied"]]),
    ({"TYPE":"not-wf","SECTIONS":"3.3.2 [60]","ID":"o-p60fail4","URI":"p60fail4.xml"}, 'da4dcab50a792c53739cb53a949bf03d21ce318ac2e7eeaf7cf64e94f02b0bc5', '60',
     'production-violated',
     "#FIXED lacks required S and AttValue.", []),
    ({"TYPE":"not-wf","SECTIONS":"3.3.2 [60]","ID":"o-p60fail5","URI":"p60fail5.xml"}, '5989685d83366aafccf8e553e83531fa2d15c924d220df5822104ccae7378bb6', '53',
     'production-violated',
     "The local #IMPLIED matches DefaultDecl, but a second default keyword prevents AttDef completion.", [["production","60","production-satisfied"]]),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'],
        'Catalog': 'xmlconf/oasis/oasis.xml', 'CatalogAttributes': attrs,
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': expectation, 'RequiredCompanions': [],
        'Rationale': rationale + ' Static original-byte rule relevance only; no parser, validation, diagnostic-order, output-comparison or execution verdict.',
        'AdditionalRules': [{'Kind': kind, 'Key': rule, 'Expectation': result,
                             'Rationale': rationale}
                            for kind, rule, result in links]
    }

CURATED_NAMED = {
    "rmt-e3e-13": {
        "Member": "xmlconf/eduni/errata-3e/E13.xml",
        "Catalog": "xmlconf/eduni/errata-3e/errata3e.xml",
        "CatalogAttributes": {
            "RECOMMENDATION": "XML1.0-errata3e",
            "SECTIONS": "E13",
            "URI": "E13.xml",
            "ID": "rmt-e3e-13",
            "TYPE": "invalid"
        },
        "Sha256": "40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14",
        "Profile": "XML10-ed5",
        "Kind": "VC",
        "Key": "vc-entdeclared",
        "Expectation": "constraint-violated",
        "RequiredCompanions": [],
        'AdditionalRules': [{'Kind': 'production', 'Key': key, 'Expectation': 'production-satisfied',
                             'Rationale': reason} for key, reason in (
            ('28a', 'The internal %pe; occurs between declarations, in DeclSep position.'),
            ('69', 'The spelling %pe; matches PEReference and names the declared parameter entity.'),
            ('68', 'The content reference &ent2; matches EntityRef syntax without a matching declaration.')
        )],
        "Rationale": "Internal %pe; expands to the declaration of ent1, not ent2; content references undeclared ent2. No standalone declaration or external subset: the parameter entity reference makes Entity Declared a VC under section 4.1, not the same-titled WFC."
    },
    "rmt-ns10-029": {
        "Member": "xmlconf/eduni/namespaces/1.0/029.xml",
        "Catalog": "xmlconf/eduni/namespaces/1.0/rmt-ns10.xml",
        "CatalogAttributes": {
            "RECOMMENDATION": "NS1.0",
            "SECTIONS": "NE05",
            "URI": "029.xml",
            "ID": "rmt-ns10-029",
            "TYPE": "not-wf"
        },
        "Sha256": "4290b4117adcee0ae6c0d68bd0f0d0e023a33c4146e9efade4b2de80c5b1c5c9",
        "Profile": "NS10-ed3",
        "Kind": "NSC",
        "Key": "xmlReserved",
        "Expectation": "constraint-violated",
        "Rationale": "xml prefix bound to an incorrect URI; actual Reserved Prefixes and Namespace Names NSC, not generic reserved-name prose."
    },
    "rmt-ns10-035": {
        "Member": "xmlconf/eduni/namespaces/1.0/035.xml",
        "Catalog": "xmlconf/eduni/namespaces/1.0/rmt-ns10.xml",
        "CatalogAttributes": {
            "RECOMMENDATION": "NS1.0",
            "SECTIONS": "5.3",
            "URI": "035.xml",
            "ID": "rmt-ns10-035",
            "TYPE": "not-wf"
        },
        "Sha256": "2cadfe2a5630e4ba7fe6a01ac33c1315bbabe801c79f87f81d93313f21941175",
        "Profile": "NS10-ed3",
        "Kind": "NSC",
        "Key": "nsc-AttrsUnique",
        "Expectation": "constraint-violated",
        "Rationale": "Repeated attribute expanded name violates Attributes Unique."
    },
    "rmt-ns10-036": {
        "Member": "xmlconf/eduni/namespaces/1.0/036.xml",
        "Catalog": "xmlconf/eduni/namespaces/1.0/rmt-ns10.xml",
        "CatalogAttributes": {
            "RECOMMENDATION": "NS1.0",
            "SECTIONS": "5.3",
            "URI": "036.xml",
            "ID": "rmt-ns10-036",
            "TYPE": "not-wf"
        },
        "Sha256": "5709143331c580c18181173d9581976545a85fd861dbef5eeeebd23309ac2b2a",
        "Profile": "NS10-ed3",
        "Kind": "NSC",
        "Key": "nsc-AttrsUnique",
        "Expectation": "constraint-violated",
        "Rationale": "Repeated attribute expanded name violates Attributes Unique."
    },
    "rmt-ns10-037": {
        "Member": "xmlconf/eduni/namespaces/1.0/037.xml",
        "Catalog": "xmlconf/eduni/namespaces/1.0/rmt-ns10.xml",
        "CatalogAttributes": {
            "RECOMMENDATION": "NS1.0",
            "SECTIONS": "5.3",
            "URI": "037.xml",
            "ID": "rmt-ns10-037",
            "TYPE": "invalid"
        },
        "Sha256": "43e727c68d00f8f7f69bb0809e5c1a4a02a1bb0dfea4c3d4b641f60fe8924c9f",
        "Profile": "NS10-ed3",
        "Kind": "NSC",
        "Key": "nsc-AttrsUnique",
        "Expectation": "constraint-satisfied",
        "Rationale": "Equal local names with distinct namespace URIs are permitted."
    },
    "ibm-invalid-P56-ibm56i12.xml": {
        "Member": "xmlconf/ibm/invalid/P56/ibm56i12.xml",
        "Catalog": "xmlconf/ibm/ibm_oasis_invalid.xml",
        "CatalogAttributes": {
            "URI": "invalid/P56/ibm56i12.xml",
            "TYPE": "invalid",
            "ID": "ibm-invalid-P56-ibm56i12.xml",
            "ENTITIES": "none",
            "SECTIONS": "3.3.1",
            "OUTPUT": "invalid/P56/out/ibm56i12.xml"
        },
        "Sha256": "eb4d5036a4a3f13a1a1e3a685b9ae932427375cc3f12404fbe1a692632974702",
        "Profile": "XML10-ed5",
        "Kind": "VC",
        "Key": "entname",
        "Expectation": "constraint-violated",
        "Rationale": "ENTITY attribute names notimage, not a declared unparsed entity. Validity-only; missing notation declaration is an additional VC, not a syntax violation."
    },
    "ibm-not-wf-P68-ibm68n04.xml": {
        "Member": "xmlconf/ibm/not-wf/P68/ibm68n04.xml",
        "Catalog": "xmlconf/ibm/ibm_oasis_not-wf.xml",
        "CatalogAttributes": {
            "URI": "not-wf/P68/ibm68n04.xml",
            "TYPE": "not-wf",
            "ID": "ibm-not-wf-P68-ibm68n04.xml",
            "ENTITIES": "none",
            "SECTIONS": "4.1"
        },
        "Sha256": "ee4199c5f500da9e7b9ea58c1f5118fad418bec73f3b40eb0ff175e49fc602bf",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "ibm-not-wf-P68-ibm68n05.xml": {
        "Member": "xmlconf/ibm/not-wf/P68/ibm68n05.xml",
        "Catalog": "xmlconf/ibm/ibm_oasis_not-wf.xml",
        "CatalogAttributes": {
            "URI": "not-wf/P68/ibm68n05.xml",
            "TYPE": "not-wf",
            "ID": "ibm-not-wf-P68-ibm68n05.xml",
            "ENTITIES": "none",
            "SECTIONS": "4.1"
        },
        "Sha256": "c8745c3cce99c967601fbe2e1a84db74dbcc30b30681e972607bd90df74e60b5",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "ibm-not-wf-P68-ibm68n07.xml": {
        "Member": "xmlconf/ibm/not-wf/P68/ibm68n07.xml",
        "Catalog": "xmlconf/ibm/ibm_oasis_not-wf.xml",
        "CatalogAttributes": {
            "URI": "not-wf/P68/ibm68n07.xml",
            "TYPE": "not-wf",
            "ID": "ibm-not-wf-P68-ibm68n07.xml",
            "ENTITIES": "none",
            "SECTIONS": "4.1"
        },
        "Sha256": "f94ef66da341326af15331a6d0ebd26cacbdfd40d340c0d5fcf34f3857b72025",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "not-wf-sa-072": {
        "Member": "xmlconf/xmltest/not-wf/sa/072.xml",
        "Catalog": "xmlconf/xmltest/xmltest.xml",
        "CatalogAttributes": {
            "TYPE": "not-wf",
            "ENTITIES": "none",
            "ID": "not-wf-sa-072",
            "URI": "not-wf/sa/072.xml",
            "SECTIONS": "4.1 [68]"
        },
        "Sha256": "f60dea67fd4e9ca6e320e0d56daeda0fc4612b301478910972d3d85fadc2a8d5",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "not-wf-sa-073": {
        "Member": "xmlconf/xmltest/not-wf/sa/073.xml",
        "Catalog": "xmlconf/xmltest/xmltest.xml",
        "CatalogAttributes": {
            "TYPE": "not-wf",
            "ENTITIES": "none",
            "ID": "not-wf-sa-073",
            "URI": "not-wf/sa/073.xml",
            "SECTIONS": "4.1 [68]"
        },
        "Sha256": "7bf6c2dd7d68c8a98dc2d5e9325839861596ec2b476224cb7f012cd0a307006c",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "not-wf-sa-076": {
        "Member": "xmlconf/xmltest/not-wf/sa/076.xml",
        "Catalog": "xmlconf/xmltest/xmltest.xml",
        "CatalogAttributes": {
            "TYPE": "not-wf",
            "ENTITIES": "none",
            "ID": "not-wf-sa-076",
            "URI": "not-wf/sa/076.xml",
            "SECTIONS": "4.1 [68]"
        },
        "Sha256": "caa48e307322b74dcebe20cbd28314a36bb989d7c6f9e0f1b9bc543b1842033c",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "not-wf-sa-077": {
        "Member": "xmlconf/xmltest/not-wf/sa/077.xml",
        "Catalog": "xmlconf/xmltest/xmltest.xml",
        "CatalogAttributes": {
            "TYPE": "not-wf",
            "ENTITIES": "none",
            "ID": "not-wf-sa-077",
            "URI": "not-wf/sa/077.xml",
            "SECTIONS": "41. [68]"
        },
        "Sha256": "fe4d6c42168ae093b85d0445a76f79e71900fa50e5e9477d9c17829c12befb21",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "not-wf-sa-078": {
        "Member": "xmlconf/xmltest/not-wf/sa/078.xml",
        "Catalog": "xmlconf/xmltest/xmltest.xml",
        "CatalogAttributes": {
            "TYPE": "not-wf",
            "ENTITIES": "none",
            "ID": "not-wf-sa-078",
            "URI": "not-wf/sa/078.xml",
            "SECTIONS": "4.1 [68]"
        },
        "Sha256": "e8cbbda56fcd2eca08b813c3166e7b63cf73b4c9b27a50719cb2b71526168007",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "not-wf-sa-180": {
        "Member": "xmlconf/xmltest/not-wf/sa/180.xml",
        "Catalog": "xmlconf/xmltest/xmltest.xml",
        "CatalogAttributes": {
            "TYPE": "not-wf",
            "ENTITIES": "none",
            "ID": "not-wf-sa-180",
            "URI": "not-wf/sa/180.xml",
            "SECTIONS": "4.1"
        },
        "Sha256": "7336ca347c971ae9adadfd1deffde9e53fb25b01b977fff19f8d0e26924eac86",
        "Profile": "XML10-ed5",
        "Kind": "WFC",
        "Key": "wf-entdeclared",
        "Expectation": "constraint-violated",
        "Rationale": "Undeclared general entity or reference preceding declaration in an attribute default; internal subset only, no parameter references."
    },
    "id05": {
        "Member": "xmlconf/sun/invalid/id05.xml",
        "Catalog": "xmlconf/sun/sun-invalid.xml",
        "CatalogAttributes": {
            "URI": "invalid/id05.xml",
            "ID": "id05",
            "SECTIONS": "3.3.1",
            "TYPE": "invalid"
        },
        "Sha256": "64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a",
        "Profile": "XML10-ed5",
        "Kind": "VC",
        "Key": "id-default",
        "Expectation": "constraint-violated",
        "Rationale": "ID attribute id2 has #FIXED \"x23\", rather than the required #IMPLIED or #REQUIRED default."
    },
    "id04": {
        "Member": "xmlconf/sun/invalid/id04.xml",
        "Catalog": "xmlconf/sun/sun-invalid.xml",
        "CatalogAttributes": {
            "URI": "invalid/id04.xml",
            "ID": "id04",
            "SECTIONS": "3.3.1",
            "TYPE": "invalid"
        },
        "Sha256": "dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d",
        "Profile": "XML10-ed5",
        "Kind": "VC",
        "Key": "id-default",
        "Expectation": "constraint-violated",
        "Rationale": "ID attribute id2 has the literal default \"x23\", rather than #IMPLIED or #REQUIRED.",
        "AdditionalRules": [
            {
                "Kind": "VC",
                "Key": "elementvalid",
                "Expectation": "constraint-violated",
                "Rationale": "The root element has no matching element declaration in the internal subset; independently violates Element Valid in section 3, not the catalog section 3.3.1."
            }
        ]
    },
    "ibm-invalid-P60-ibm60i02.xml": {
        "Member": "xmlconf/ibm/invalid/P60/ibm60i02.xml",
        "Catalog": "xmlconf/ibm/ibm_oasis_invalid.xml",
        "CatalogAttributes": {
            "URI": "invalid/P60/ibm60i02.xml",
            "TYPE": "invalid",
            "ID": "ibm-invalid-P60-ibm60i02.xml",
            "ENTITIES": "none",
            "SECTIONS": "3.3.2",
            "OUTPUT": "invalid/P60/out/ibm60i02.xml"
        },
        "Sha256": "b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9",
        "Profile": "XML10-ed5",
        "Kind": "VC",
        "Key": "FixedAttr",
        "Expectation": "constraint-violated",
        "Rationale": "Attribute chapter on one is JavaBeans, differing from its declared #FIXED value Introduction."
    },
    "id08": {
        "Member": "xmlconf/sun/invalid/id08.xml",
        "Catalog": "xmlconf/sun/sun-invalid.xml",
        "CatalogAttributes": {
            "URI": "invalid/id08.xml",
            "ID": "id08",
            "SECTIONS": "3.3.1",
            "TYPE": "invalid"
        },
        "Sha256": "3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a",
        "Profile": "XML10-ed5",
        "Kind": "VC",
        "Key": "idref",
        "Expectation": "constraint-violated",
        "Rationale": "IDREF d36d has no matching ID attribute anywhere in the document."
    },
    "id09": {
        "Member": "xmlconf/sun/invalid/id09.xml",
        "Catalog": "xmlconf/sun/sun-invalid.xml",
        "CatalogAttributes": {
            "URI": "invalid/id09.xml",
            "ID": "id09",
            "SECTIONS": "3.3.1",
            "TYPE": "invalid",
            "ENTITIES": "none", "RECOMMENDATION": "XML1.0", "NAMESPACE": "yes"
        },
        "Sha256": "dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f",
        "Profile": "XML10-ed5",
        "Kind": "VC",
        "Key": "idref",
        "Expectation": "constraint-violated",
        "Rationale": "IDREFS contains d36 and ee38; only d36 has a matching ID, leaving ee38 unresolved.",
        "RequiredCompanions": [],
        "AdditionalRules": [
            {"Kind": "production", "Key": "6", "Expectation": "production-satisfied",
             "RequiresValidation": True,
             "Rationale": "Normalized IDREFS d36 ee38 matches [6] Names. The unresolved ee38 violates VC IDREF independently of the satisfied value grammar; no retrieval is needed."}
        ]
    }
}


# XMLTEST originals: forbidden references are established without fetching SYSTEM nul.
for suffix, entities, section, sha, key, rationale in (
    ('081', 'general', '3.1',
     '21c36d3b7ad30dfe6ecd1fb32af0a4b3994e6c28b3545a0633fa10ef144f4f34',
     'NoExternalRefs',
     'Explicit a="&e;" directly references external parsed entity e (SYSTEM "nul") in an attribute value, violating No External Entity References. External bytes are unnecessary; static relevance does not change legacy policy exclusion.'),
    ('082', 'general', '3.1',
     'c38676feb8bbe85fc3e24cb06de77492865a89c4c44180f345336ae88e0b6a0b',
     'NoExternalRefs',
     'The CDATA default for a directly references external parsed entity e (SYSTEM "nul"); doc omits a. No External Entity References applies to the default literal without fetching external bytes.'),
    ('083', 'none', '4.2.2 [76]',
     'abd478cdf9f020caa49f4231bb6a11cd654cd66a2b87bda4022416cc71712051',
     'textent',
     'Content &e; names an unparsed entity declared SYSTEM "nul" NDATA n, violating Parsed Entity. Undeclared notation n is a separate Notation Declared VC, not necessary to establish this WFC. No attribute reference or external retrieval is involved.'),
    ('084', 'none', '4.1',
     '8af4abf2c8ef8dd803eb47a6861596955d72d91a710216f1ec371174259718df',
     'textent',
     'The CDATA default for a contains &e; naming unparsed SYSTEM "nul" NDATA n; doc omits a. Parsed Entity forbids this reference. Undeclared notation n is a separate VC, not needed for the WFC; no external bytes are needed.'),
):
    case_id = 'not-wf-sa-' + suffix
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/xmltest/not-wf/sa/{suffix}.xml',
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {
            'TYPE': 'not-wf', 'ENTITIES': entities, 'ID': case_id,
            'URI': f'not-wf/sa/{suffix}.xml', 'SECTIONS': section,
            'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes',
        },
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'WFC', 'Key': key,
        'Expectation': 'constraint-violated', 'Rationale': rationale,
        'RequiredCompanions': [],
    }
    if suffix == '084':
        CURATED_NAMED[case_id]['AdditionalRules'] = [{
            'Kind': 'WFC', 'Key': 'NoExternalRefs',
            'Expectation': 'constraint-violated',
            'Rationale': 'The same default &e; also directly references an external entity, simultaneously violating No External Entity References. NDATA makes e unparsed, not internal; the independent Parsed Entity WFC still applies. No retrieval or diagnostic ordering is claimed.',
        }]


# Third-edition errata originals: curated ed5 relevance, not raw erratum citations.
for suffix, category, sha, key, expectation, rationale in (
    ('05a', 'valid', 'ff5df21e7697285ba98c633ff7f9e7703dfa3a040b947a90cf37b4e4f0eeba8d',
     'elementvalid', 'constraint-satisfied',
     'Element Valid clause 3: foo (#PCDATA|foo)* admits character data and the actual CDATA section; there are no child elements.'),
    ('05b', 'valid', '3d378aee9754b528947c779a3d22a3a9a882b9686e9817fa5608cade9d1fc3c8',
     'elementvalid', 'constraint-satisfied',
     'Element Valid clause 4: foo ANY admits the actual character data, CDATA section, comment and PI; there are no child elements requiring declarations.'),
    ('06a', 'invalid', 'a96aca18afa22544c1732bd83ee3d6b34ff8ec7c5bba1d6700373ca24a44e4f6',
     'defattrvalid', 'constraint-violated',
     'Unused IDREF default 34 fails Name. Explicit a=g0034 is a Name and matches actual ID id=g0034.'),
    ('06b', 'invalid', 'a0e89f0cdde7c575f42e1ce8f5f15a27c4c2272ea8650eaacd62c5af0a7f71e9',
     'defattrvalid', 'constraint-violated',
     'Unused ENTITY default 34 fails Name. Explicit a=ent names the declared unparsed entity ent with declared notation not; SYSTEM literals require no retrieval.'),
    ('06c', 'invalid', 'a3061628bc22e67a03b511fe2167b5f7d806d00135d23b479ea35722c683157a',
     'defattrvalid', 'constraint-violated',
     'Unused IDREFS default 34 fails Names. Explicit a=g0034 is a one-token Names list matching actual ID id=g0034.'),
    ('06d', 'invalid', '448eb6604010ad5ae4a6debe0c3d4e7c19f03ef639f89a1a05ac5bb14b5da693',
     'defattrvalid', 'constraint-violated',
     'Unused ENTITIES default 34 fails Names. Explicit a=ent is a one-token Names list naming the declared unparsed entity ent with notation not; no retrieval is needed.'),
    ('06e', 'invalid', '6687106053b772cca410078fb10877305a3d9ec46e0652b224e90dfcd9b35cf2',
     'defattrvalid', 'constraint-violated',
     'Unused NMTOKEN default 34+ fails Nmtoken because of +. Explicit a=34 satisfies Nmtoken; unlike Name, a digit may start it.'),
    ('06f', 'invalid', '599a3f2dea7feee0b95f716f7e02f24ecbf74ead81e3681e676b403d0606bb5e',
     'defattrvalid', 'constraint-violated',
     'Unused NMTOKENS default 34+ fails Nmtokens because of +. Explicit a=34 is a legal one-token Nmtokens list.'),
    ('06g', 'invalid', '464b7f717614676dd85a3a3735ca95631dd2e53dca5e13f381053e715c7425da',
     'defattrvalid', 'constraint-violated',
     'Unused NOTATION default not2 is a Name and a declared notation, but is not in (not). Enumeration membership is required by defattrvalid even for unused defaults. Explicit a=not is permitted; foo ANY contains junk.'),
    ('06h', 'invalid', '56e892f89e781b7b8007a89d5d6df2fbcdc47c7603b39db47c2e530bb6d017a1',
     'defattrvalid', 'constraint-violated',
     'Unused enumeration default four is a Nmtoken but not in (one|two|three). Explicit a=one is permitted; unused defaults still require enumeration membership.'),
    ('06i', 'valid', 'd84b73c3a9ad32732cb2d7253380c095d0b8a452f63d22b313c320179821811b',
     'defattrvalid', 'constraint-satisfied',
     'Unused IDREF ref and ENTITY ent defaults undef both satisfy Name. Non-syntactic target checks apply only when defaulted: actual id=g0034, ref=g0034 and ent=ent resolve to the actual ID and declared unparsed entity with notation not. No NOTATION attribute is tested and no SYSTEM resource is retrieved.'),
    ('12', 'not-wf', '21a46082eda3b61dc11430840bb0f0eca4f62af47a89f9d543001716ac2bec1a',
     'NoExternalRefs', 'constraint-violated',
     'The CDATA default contains a direct &ent; reference to an external parsed entity (SYSTEM ent), violating No External Entity References even though explicit a="not defaulted" overrides it. This is a WFC, not validity or a retrieval attempt; external bytes are unnecessary.'),
):
    case_id = 'rmt-e3e-' + suffix
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/eduni/errata-3e/E{suffix}.xml',
        'Catalog': 'xmlconf/eduni/errata-3e/errata3e.xml',
        'CatalogAttributes': {
            'RECOMMENDATION': 'XML1.0-errata3e', 'SECTIONS': 'E' + suffix[:2],
            'URI': f'E{suffix}.xml', 'ID': case_id, 'TYPE': category,
            'ENTITIES': 'none', 'NAMESPACE': 'yes',
        },
        'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'WFC' if suffix == '12' else 'VC', 'Key': key,
        'Expectation': expectation, 'Rationale': rationale,
        'RequiredCompanions': [],
    }


# Sun invalid originals: static VC relevance, not validator diagnostics.
for case_id, stem, section, sha, key, rationale in (
    ('id01', 'id01', '3.3.1',
     'f17a090629afee960b55d91f7225f4ceaa66b328b390c55860709d957c6c453b', 'id',
     'ID 42a is not a Name because it begins with a digit; this is spelling, not duplicate-ID evidence.'),
    ('id02', 'id02', '3.3.1',
     'd344a499cff884668fbc4f69dad276e32b8b50b6da2d29d601d8e6b8ef14c2be', 'id',
     'Two attributes elements carry the same legal Name a42 as ID; uniqueness, not Name spelling, violates VC ID.'),
    ('id03', 'id03', '3.3.1',
     '4de5453feda5bd339b3b564e605e36ed9425ae8f27cf7166c9a98eb4139b5637', 'one-id-per-el',
     'Internal id2 and external id are both ID declarations for attributes. The type is unused by <root/>, but One ID per Element Type still applies; both defaults are legal #IMPLIED.'),
    ('id06', 'id06', '3.3.1',
     '669e35f1920c604cff6a0c2b46d2a4923d9009dc6936bc96ba0830abab2a09b5', 'idref',
     'IDREF 36d is not a Name and no ID value occurs anywhere in the document. Lexical failure and lack of a matching ID are separate obligations of VC IDREF.'),
    ('inv-required00', 'required00', '3.3.2',
     '9dfb59a4d2c10abc975497788ee1a9468af22ea8158d86babea147e68683f9bc', 'RequiredAttr',
     'root omits req, declared CDATA #REQUIRED; this is missing-attribute validity, not invalid value syntax.'),
    ('inv-required02', 'required02', '3.1 2.12',
     'dcade97dc188ba603681bba433335db7464124b5584bf8da70e5e34e5c3e791b', 'ValueType',
     'xml:lang=en is undeclared in the internal subset. Attribute Value Type requires a declaration even for xml:lang; en is not an invalid language value or a namespace-binding failure.'),
    ('root', 'root', '2.8',
     '2bd5ac9c630983a46eaafd60a796ed5719c8e78123e797d95f34c02db76d227c', 'vc-roottype',
     'DOCTYPE names attributes but the document element is root. The external subset declares root; standalone=yes plus an external subset alone is not a Standalone Document Declaration violation. No attributes element uses the external default.'),
    ('empty', 'empty', '2.4 2.7 [18] 3',
     'c3a4e38bfd2d92f73692267f94f9ea6a0248e5ef75cba47676a73e05ad48051b', 'elementvalid',
     'The CRLF original has four a children, satisfying (a+). Internal empty and space have literal replacements empty and one space, not character-reference replacement text. CDATA sections (empty between the second and third a, one space between the third and fourth) do not match S and violate Element Valid clause 2. They are not inside the EMPTY a elements. Physical CRLF is normalized under section 2.11; no rewritten fixture or isolated diagnostic is claimed.'),
):
    external = case_id in ('id01', 'id02', 'id03', 'root')
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/sun/invalid/{stem}.xml',
        'Catalog': 'xmlconf/sun/sun-invalid.xml',
        'CatalogAttributes': {
            'URI': f'invalid/{stem}.xml', 'ID': case_id,
            'SECTIONS': section, 'TYPE': 'invalid',
            'ENTITIES': 'parameter' if external else 'none',
            'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes',
        },
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': key,
        'Expectation': 'constraint-violated', 'Rationale': rationale,
        'RequiredCompanions': ([{
            'Member': 'xmlconf/sun/valid/sa.dtd', 'Bytes': 1062,
            'Sha256': 'e7e377a4d1cc47387984267490f2402fef5519f455101efb99594ef6db3e2c20',
        }] if external else []),
    }


# Original catalog identities, including catalog-DTD defaults. Value grammar is
# judged after §3.3.3 normalization, separately from IDREF/ENTITY semantics.
for case_id, catalog, uri, section, category, sha, kind, key, expectation, rationale, links in (
    ('o-p06pass1', 'xmlconf/oasis/oasis.xml', 'p06pass1.xml', '2.3 [6]', 'valid',
     'aa54307484d873969d60116aa8fdf48d7b9d1638dd09cda9c0acc3be01c2da78',
     'production', '6', 'production-satisfied',
     'After attribute-value normalization, the space-, newline- and tab-separated IDREFS lists are A1 A2 A3; the single A1 also matches [6] Names. Each name resolves to a declared ID. No external resources are needed.',
     [('VC', 'idref', 'constraint-satisfied')]),
    ('o-p06fail1', 'xmlconf/oasis/oasis.xml', 'p06fail1.xml', '2.3 [6]', 'invalid',
     '617f36eef7673e39e6876ed3f07074e45423be6e4c5b0b3083c4c85b2735d6aa',
     'production', '6', 'production-violated',
     'The explicit refs="" remains empty after normalization and fails [6], which requires at least one Name. This is lexical failure, not a missing #REQUIRED attribute or an unresolved reference token. VC IDREF requires the Names grammar too; a nonvalidating processor need not reject it.',
     [('VC', 'idref', 'constraint-violated')]),
    ('id07', 'xmlconf/sun/sun-invalid.xml', 'invalid/id07.xml', '3.3.1', 'invalid',
     '6516a9b3cbd16e36cbccff412ecaaea8d708ee706e7edd43a70b1bf59ce6e064',
     'VC', 'idref', 'constraint-violated',
     'Normalized IDREFS d36 36d fails [6] because 36d is not a Name. No ID attributes occur, so d36 is also unresolved; lexical validity and reference resolution are separate obligations.',
     [('production', '6', 'production-violated')]),
    ('attr02', 'xmlconf/sun/sun-invalid.xml', 'invalid/attr02.xml', '3.3.1', 'invalid',
     '211e1d3f1a067e1fe1338c41caf5efb14f49651e96459e2e388ed80f8267d7b0',
     'VC', 'entname', 'constraint-violated',
     'Normalized ENTITIES apple apple food satisfies [6]. Repeating apple is legal and apple names a declared unparsed entity, but food is undeclared, violating Entity Name. The SYSTEM identifier of apple is not retrieved.',
     [('production', '6', 'production-satisfied')]),
    ('attr12', 'xmlconf/sun/sun-invalid.xml', 'invalid/attr12.xml', '3.3.2', 'invalid',
     '4ff3f4d95d92cc048d7e3d0ea7e5447b86bfbe64e456241834185d2fc4758a2d',
     'VC', 'defattrvalid', 'constraint-violated',
     'The unused ENTITIES default brittannica 2orldbook fails [6]: 2orldbook is not a Name or a declared entity. The REC VC Attribute Default Value Syntactically Correct (historically called Attribute Default Value Legal) applies even though explicit value brittannica is a legal single Name naming an unparsed entity. The declared worldbook is a parsed entity, not the token 2orldbook and not an acceptable unparsed ENTITY target. No SYSTEM identifier is retrieved. The default fails [6]; the explicit value satisfies [6], not a global grammar failure.',
     [('production', '6', 'production-violated'), ('VC', 'entname', 'constraint-satisfied')]),
):
    CURATED_NAMED[case_id] = {
        'Member': catalog.rsplit('/', 1)[0] + '/' + uri,
        'Catalog': catalog,
        'CatalogAttributes': {'TYPE': category, 'SECTIONS': section, 'ID': case_id, 'URI': uri,
                              'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': kind, 'Key': key,
        'Expectation': expectation, 'Rationale': rationale,
        'RequiredCompanions': [],
        **({'RequiresValidation': True} if kind == 'production' else {}),
        'AdditionalRules': [
            {'Kind': k, 'Key': rule, 'Expectation': result,
             **({'RequiresValidation': True} if k == 'production' else {}),
             'Rationale': rationale + (' Entity Name is satisfied for the explicit value only; the unused default is judged separately.'
                                      if case_id == 'attr12' and k == 'VC' else '')}
            for k, rule, result in links
        ]
    }


# Remaining Sun invalid attribute originals. §3.3.2 explicitly includes
# enumerated-value membership; its lexical-only note does not waive that bullet.
for suffix, sha, key, rationale, links in (
    ('01', 'fffcfeb316e9b7428d5dd9d423dd0fc10b59b886febef654d92f54e268a2e5a5', 'entname',
     'Explicit ENTITY food is a Name but no entity food is declared, violating Entity Name.', []),
    ('03', 'c8b7a272f49d216cef26ab8d066394530508c831df3c13035b0444def70a515c', 'notatn',
     'Explicit candy names a declared notation but is not in (fruit | vegetable), violating Notation Attributes. Independently, root is declared EMPTY with a NOTATION attribute.',
     [('NoNotationEmpty', 'constraint-violated', 'root is EMPTY yet declares NOTATION type; this is independent of the explicit value.')]),
    ('04', '2be09acd47bdc995b608598a31aeefa48bc35f3dfb69bf26929ae12c4d60e89c', 'notatn',
     'Explicit fruit is listed and declared, but listed vegetable has no notation declaration. Independently, root is EMPTY with a NOTATION attribute.',
     [('NoNotationEmpty', 'constraint-violated', 'root is EMPTY yet declares NOTATION type, independently of the undeclared vegetable.')]),
    ('05', 'f1c398731f7428fdd60636b2f5f8b6993d7213500e5d6ad70725d02558c0ec02', 'nmtok',
     'Explicit NMTOKEN dev@null contains @, excluded from NameChar, and fails Name Token.', []),
    ('06', '40511cc1ee887788513d038475ac79a447ea7f213585c4a5300c1695cbb3b7bc', 'nmtok',
     'The actual declaration is singular NMTOKEN, despite the catalog and comment saying NMTOKENS. Normalized now is the time!? is not one Nmtoken: spaces, ! and ? are excluded.', []),
    ('07', '432ecff2114394b512045a6774571d5de2102e495e45805393599be7e9339921', 'enum',
     'Explicit money is not in (fruit | vegetable), violating Enumeration; the declared default fruit is a listed value.', []),
    ('08', '269599b1916389c969381219a35f14a398699188e55bef82ae8bd57cce41b8cc', 'FixedAttr',
     'Explicit xmlns http://over.the.rainbow.com/somewhere differs from the CDATA #FIXED default http://java.sun.com/historical. This is the DTD Fixed Attribute Default VC, not a namespace constraint violation.', []),
    ('09', '17f8eb2052972ba812b965b24eabd71b9dfcb09a05051e817174085ea8fe47ca', 'defattrvalid',
     'IDREF default 42 is not a Name. identifier omits value, so the default applies; its name attribute is undeclared. The actual sole ID is i-am-not-a-number, not 42.',
     [('idref', 'constraint-violated', 'Defaulted IDREF 42 fails Name and has no matching ID; the sole actual ID is i-am-not-a-number.'),
      ('ValueType', 'constraint-violated', 'identifier explicitly supplies undeclared attribute name; this does not supply its declared value attribute.')]),
    ('10', '61f7203ea5e996130317fde24b757cd1ac2f661019fb9e3e0926e9af6af12b8c', 'defattrvalid',
     'IDREFS default i-am-not-a-number 42 fails Names because 42 is not a Name. identifier omits value, so the default applies; its explicit name attribute is undeclared.',
     [('idref', 'constraint-violated', 'Defaulted i-am-not-a-number matches the sole actual ID i-am-not-a-number; 42 is not a Name and has no matching ID.'),
      ('ValueType', 'constraint-violated', 'identifier supplies undeclared name, not the omitted declared value attribute.')]),
    ('11', '9a83f2a4324038e34b9f39ebab423b26a515eda9dffb1523f1a2438583e1f707', 'defattrvalid',
     'Unused ENTITY default 2orldbook fails Name even though explicit brittannica overrides it. worldbook is a different token and denotes a parsed entity; no SYSTEM identifier is retrieved.',
     [('entname', 'constraint-satisfied', 'Explicit brittannica names a declared unparsed entity with declared notation encyclopaedia. Entity Name is satisfied for this explicit value, not asserted for the unused default.')]),
    ('13', '0566d4694734191e5a23833442f82585eb80251581ebb0a3e2d6e53bd5f64ba9', 'defattrvalid',
     'Unused NMTOKEN default alpha/beta fails Nmtoken because slash is excluded; explicit brittannica overrides it.',
     [('nmtok', 'constraint-satisfied', 'Explicit brittannica is one legal Nmtoken; the default is judged separately.')]),
    ('14', '6216cdf8ab0a57abae7d082f312b24b7c9fe4f1c830562095d3070f2cadb503b', 'defattrvalid',
     'Unused NMTOKENS default alpha beta $gamma fails Nmtokens because $ is excluded; explicit zeta eta iota overrides it.',
     [('nmtok', 'constraint-satisfied', 'Explicit zeta eta iota is a legal Nmtokens list; the unused default is judged separately.')]),
    ('15', '838a4504995d86d210d9b270af75c7d1ab9ab9c6b5d7d7ed5e0ae635c6e3942c', 'defattrvalid',
     'Unused NOTATION default encarta is a Name but is not in (brittannica | worldbook). Section 3.3.2 explicitly requires enumerated defaults to match a listed value, even with an explicit override.',
     [('notatn', 'constraint-satisfied', 'Explicit source brittannica is listed and both listed notations brittannica and worldbook are declared; this does not judge the unused default.'),
      ('NoNotationEmpty', 'constraint-violated', 'reference is declared EMPTY yet has a NOTATION attribute, independently of its default or explicit value.')]),
    ('16', '5466d1cf5315cad2fa0d2cf4bc61a44995be69617d3309d9309a7ae2d83c1bee', 'defattrvalid',
     'Unused enumeration default encarta is an Nmtoken but not in (brittannica | worldbook). Section 3.3.2 explicitly requires membership even though explicit brittannica overrides it.',
     [('enum', 'constraint-satisfied', 'Explicit brittannica matches a listed token; this scoped Enumeration satisfaction does not excuse the unused default.')]),
):
    case_id = f'attr{suffix}'
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/sun/invalid/{case_id}.xml',
        'Catalog': 'xmlconf/sun/sun-invalid.xml',
        'CatalogAttributes': {'TYPE': 'invalid', 'SECTIONS': '3.3.1' if int(suffix) < 8 else '3.3.2',
                              'ID': case_id, 'URI': f'invalid/{case_id}.xml',
                              'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': key,
        'Expectation': 'constraint-violated', 'Rationale': rationale,
        'RequiredCompanions': [],
        'AdditionalRules': [
            {'Kind': 'VC', 'Key': rule, 'Expectation': expectation, 'Rationale': reason}
            for rule, expectation, reason in links
        ]
    }


# Raw section 1 is not an exact citation: compare normalized namespace names
# under NS10-ed3 §2.3 before applying §6.3 Attributes Unique.
for suffix, category, sha, expectation, rationale in (
    ('007', 'valid', 'f3541e84b6a28dc9f22ab5fbe784699f37b55e16789893017011078db357deb6', 'constraint-satisfied',
     'The namespace names http://example.org/wine, http://Example.org/wine and http://example.org/Wine differ by exact codepoints. Case folding, including host case folding, is not namespace comparison; the three attr expanded names are distinct.'),
    ('008', 'valid', '4735825bcc0f7f6b3d831324ec1fd13770aafdc691b50763852bd98c9e61e1d8', 'constraint-satisfied',
     'The namespace names http://example.org/~wilbur, http://example.org/%7ewilbur and http://example.org/%7Ewilbur differ by exact codepoints. Neither percent decoding nor percent-escape case normalization is permitted; the three attr expanded names are distinct.'),
    ('009', 'not-wf', 'f502fb7c36fe61a0cdc67bb98efe6962d92eb6b5e94202a627a621db88f6f70c', 'constraint-violated',
     'Both namespace declarations literally contain http://example.org/~wilbur, so a:attr and b:attr have the same expanded name {http://example.org/~wilbur}attr.'),
    ('010', 'not-wf', 'fe52417b26d98d7741f9b8c6a2d1077303096deb852180dcbedf3587591f9974', 'constraint-violated',
     'XML §3.3.3 replaces the numeric character reference &#x7E; with ~ in xmlns:b. Both normalized namespace names are http://example.org/~wilbur, so a:attr and b:attr duplicate one expanded name; this is not URI percent decoding.'),
    ('011', 'not-wf', '5eb43e37937dc0569199c74b9556e7eed725b605dc0dac20e2f7b15366ca91d4', 'constraint-violated',
     'XML §3.3.3 expands the internally declared general entity tilde to ~ in xmlns:b. Both normalized namespace names are http://example.org/~wilbur, so a:attr and b:attr duplicate one expanded name. No external resource is needed.'),
    ('012', 'not-wf', '4dede8c9498eadf6d39dbec5f1afa489d5ef6df95b9a1bdc4d453bb99344671b', 'constraint-violated',
     'The internal subset declares xmlns:b as non-CDATA NMTOKEN. XML §3.3.3 removes its leading and trailing spaces, making both namespace names urn:xyzzy; a:attr and b:attr duplicate {urn:xyzzy}attr. This normalization judgment is not a DTD validity verdict.'),
):
    case_id = f'rmt-ns10-{suffix}'
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/eduni/namespaces/1.0/{suffix}.xml',
        'Catalog': 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'NS1.0', 'SECTIONS': '1',
                              'URI': f'{suffix}.xml', 'ID': case_id, 'TYPE': category},
        'Sha256': sha, 'Profile': 'NS10-ed3', 'Kind': 'NSC', 'Key': 'nsc-AttrsUnique',
        'Expectation': expectation,
        'Rationale': 'NS10-ed3 §2.3 compares namespace names after XML attribute-value normalization (§3.3.3); §6.3 applies Attributes Unique. ' + rationale
    }


# Historical section 5.3: attribute uniqueness is independent of DTD validity.
for suffix, sha, rationale in (
    ('038', '79977d740500941275ced9bd9be883d1c31fbc972dfc2559d6b20b0f4259474e',
     'a:attr expands to {http://example.org/~wilbur}attr; unprefixed attr has no namespace. No default namespace is declared and bar has no namespace.'),
    ('039', '1a8cc7d5962271c8dc4197e8daca681359e47f88c334cf4fdd9308b101203899',
     'a:attr expands to {http://example.org/~wilbur}attr; unprefixed attr has no namespace despite the wilbur default. Element b:bar is in http://example.org/~kipper; its namespace does not change attribute uniqueness.'),
    ('040', '051d767fc95489601c86cb04589070859a2c55a157b88f02518597d9787a1eb5',
     'a:attr expands to {http://example.org/~wilbur}attr; unprefixed attr has no namespace. The wilbur default applies to element bar, not to attr, so the attributes are distinct.'),
    ('041', 'ba24c9a10d3a32279d4b1682941e7938969ce4106a7ade3f45b7d5bd70333fa5',
     'a:attr expands to {http://example.org/~wilbur}attr; unprefixed attr has no namespace. No default namespace is declared; element a:bar shares the prefixed attribute namespace without affecting uniqueness.'),
):
    case_id = f'rmt-ns10-{suffix}'
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/eduni/namespaces/1.0/{suffix}.xml',
        'Catalog': 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'NS1.0', 'SECTIONS': '5.3',
                              'URI': f'{suffix}.xml', 'ID': case_id, 'TYPE': 'invalid'},
        'Sha256': sha, 'Profile': 'NS10-ed3', 'Kind': 'NSC', 'Key': 'nsc-AttrsUnique',
        'Expectation': 'constraint-satisfied',
        'Rationale': rationale + ' Attributes Unique is satisfied, not a DTD validity verdict.'
    }


# Reviewed original XML plus required external-subset sources, not parser retrievals.
for suffix, sha, size, dtd_sha, rationale in (
    ('01', 'cb07173bc18c649c7ea949f2ec15b96ddcff3175fa90e6004bbb303a6c1fc3b0', 45,
     '64e55647c7ac58ac8a735caa4ccc2eac9f797de71aacfddd33577dbb864d1ce1',
     'standalone=yes but animal omits color, whose external declaration supplies the fixed default yellow.'),
    ('03', '948502a42d43a8021639d2bb860125ef90a53518e2eeaef5274f0d53e7acf99e', 40,
     '81b43cb8c44ebec3f9a869bdeea2ba26120008837e1c3536e9ecc5818be7cbd9',
     'standalone=yes but externally declared NMTOKEN class requires trimming surrounding whitespace beyond CDATA normalization.'),
    ('04', 'b5abd4e775d8e021478a075a01266184712d6059107b78105c2feeed6fa3fabe', 83,
     'cbe06e79bc8723d5d24fbbb6544b509c6e5191506babae0d31981a759d051654',
     'standalone=yes but whitespace occurs directly in animal, externally declared with element-only (a,b,c) content; xml:space=preserve does not waive this VC.'),
):
    filename = f'ibm32i{suffix}.xml'
    case_id = f'ibm-invalid-P32-{filename}'
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/ibm/invalid/P32/{filename}',
        'Catalog': 'xmlconf/ibm/ibm_oasis_invalid.xml',
        'CatalogAttributes': {
            'URI': f'invalid/P32/{filename}', 'TYPE': 'invalid', 'ID': case_id,
            'ENTITIES': 'parameter', 'SECTIONS': '2.9',
            'OUTPUT': f'invalid/P32/out/{filename}'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': 'vc-check-rmd',
        'Expectation': 'constraint-violated', 'Rationale': rationale,
        'AdditionalRules': [{'Kind': 'production', 'Key': '32',
                             'Expectation': 'production-satisfied',
                             'Rationale': 'The original standalone=yes declaration has required S, exact keyword, Eq and matching quotes around yes; lexical [32] is satisfied independently of the standalone VC violation.'}],
        'RequiredCompanions': [{'Member': f'xmlconf/ibm/invalid/P32/ibm32i{suffix}.dtd',
                                'Bytes': size, 'Sha256': dtd_sha}]
    }




# Sun original standalone=yes witnesses: validity, not catalog-label inference.
for suffix, size, sha, rationale in (
    ("01", 213, "20e19d8c195fa8ab48b459c39ed9906423b13229f76b338bbea8c033f1cde8b2",
     "Clause 4: root has externally declared element content (child|attributes)* and literal whitespace directly before and after child. The text inside child is permitted by its (#PCDATA) declaration, not the standalone witness."),
    ("02", 734, "f3f1ef3c2ba56b132a3b0de61ce18a92049d6428ecab161a793c1c5adc098ceb",
     "Clauses 1 and 3: token is absent and receives external enumeration default a. Explicit notation is ENUMERATION (nonce|foo|bar), not NOTATION, and normalizes to nonce; nmtoken NMTOKEN becomes this-gets-normalized; nmtokens NMTOKENS becomes this\\r\\n also gets normalized (CR/LF remain). id ID and idref IDREF become number99; idrefs IDREFS becomes number99 number99 number99. First internal-subset entity internal, replacement \" number99\", wins over the later external declaration; the shadowed replacement containing &number; is not used. entity ENTITY becomes unparsed-1; entities ENTITIES becomes unparsed-1 unparsed-2. cdata CDATA remains nothing happens to this one!. The declared unparsed entities are attribute values, not parsed entity references or retrieval requests."),
    ("04", 172, "9b8829bde896d1818fcec9115ee5406ec839e7e196abc905f7ad4ee761ef1999",
     "Clause 1: attributes has no explicit attributes; external token enumeration (a|b|c) defaults to a. Every other attribute is #IMPLIED and stays absent, including id/idref/idrefs: no internal or external entity substitution occurs. The trailing PI supplies no attribute value."),
    ("05", 173, "9f7998f22f55c874b3e2675e9244d3d15ff9e30d7266c4561485bb32265f68ec",
     "Clause 3: explicit token enumeration (a|b|c) value \" c \" normalizes to c; its default a is not used."),
    ("06", 200, "bb249d8e1ce88ad08e31b441442c618405811891f2be5b6dc8f8fdd445366996",
     "Clause 3: explicit notation=\" nonce \" normalizes to nonce. Despite the catalog/comment label, its effective type is ENUMERATION (nonce|foo|bar), not NOTATION. Explicit token=b is unchanged, so no default is used."),
    ("07", 212, "6d99b4bc15cbe3f5b2fe71d7168e8e90dd86a0d8b57a2de7526f098070108afc",
     "Clause 3: explicit nmtoken NMTOKEN value \" this-gets-normalized \" becomes this-gets-normalized. Explicit token=b is unchanged."),
    ("08", 238, "db8d47280f1560054f5c416179aef47e478508ec8d8caa604574e0a6ecc6d2e0",
     "Clause 3: explicit nmtokens NMTOKENS value \" this&#x0d;&#x0a; also\\t gets&#x20; normalized \" becomes this\\r\\n also gets normalized. Literal tab maps to space, direct numeric CR/LF remain, and only #x20 is trimmed/collapsed in the final non-CDATA step. Explicit token=b is unchanged."),
    ("09", 187, "2433b15bbe22a1df5548f976fafe7ae035691c557a0c1427d0de2b5ce2132331",
     "Clause 3: explicit id ID value tab+cindy+space normalizes to cindy. Explicit token=b is unchanged."),
    ("10", 212, "3a736581993d541e66189797c617d8ac8294de7d271de253e3806689c0a71beb",
     "Clause 3: explicit idref IDREF value with leading space and trailing literal newline/spaces normalizes to id43, matching explicit id ID id43. Explicit token=b is unchanged."),
    ("11", 234, "af9211925b64028cf5045b0ebfcd7c8a64728f5c3fc85e666fac94139d8201b2",
     "Clause 3: explicit idrefs IDREFS value with literal spaces/newline/tab normalizes to date28 date28 date28, each matching explicit id ID date28. Explicit token=b is unchanged."),
    ("12", 200, "e0ebc38bd784f0a1212a2a7f39c580bcc594c043bc277f54ab911800ea75bf09",
     "Clause 3: explicit entity ENTITY value \" unparsed-1 \" becomes unparsed-1, an externally declared unparsed entity name, not a parsed entity reference or retrieval. Explicit token=b is unchanged."),
    ("13", 232, "e56afb23b31fd225a33233cd4ffd96f56bbdb38a5a2415b4e0046da0a06ce354",
     "Clause 3: explicit entities ENTITIES value with literal newlines/spaces/tabs becomes unparsed-1 unparsed-2, both declared unparsed entity names, not retrieval requests. Explicit token=b is unchanged."),
    ("14", 291, "2457653d2adc9b4dc7fc2636c570861e2dec37b0a9bbe00d9c64b047147160dc",
     "Clause 4: root has externally declared element content (child|attributes)* and whitespace directly inside root, supplied by CDATA sections before and after child. This is character data, not lexical S; independently Element Valid clause 2 is violated. The ordinary text inside child is permitted by (#PCDATA)."),
):
    case_id = 'inv-not-sa' + suffix
    CURATED_NAMED[case_id] = {
        'Member': 'xmlconf/sun/invalid/not-sa' + suffix + '.xml',
        'Catalog': 'xmlconf/sun/sun-invalid.xml',
        'CatalogAttributes': {
            'URI': 'invalid/not-sa' + suffix + '.xml', 'ID': case_id,
            'ENTITIES': 'parameter', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes',
            'SECTIONS': '3' if suffix == '14' else '2.9',
            'TYPE': 'invalid'},
        'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'VC', 'Key': 'vc-check-rmd', 'Expectation': 'constraint-violated',
        'RequiredCompanions': [{
            'Member': 'xmlconf/sun/valid/sa.dtd', 'Bytes': 1062,
            'Sha256': 'e7e377a4d1cc47387984267490f2402fef5519f455101efb99594ef6db3e2c20'}],
        'Rationale': rationale + ' All originals say standalone=yes. No OUTPUT attribute is present. Other #IMPLIED attributes stay absent; declarations alone do not substitute entities. Static original-byte review only; no parser, resolver, validation, output comparison or runtime credit.'
    }
    if suffix in ('02', '08'):
        CURATED_NAMED[case_id]['AdditionalRules'] = [{
            'Kind': 'VC', 'Key': 'nmtok', 'Expectation': 'constraint-violated',
            'Rationale': 'After section 3.3.3 normalization, nmtokens contains direct character-reference CR and LF between this and a space. [8] Nmtokens permits only #x20 separators, not CR/LF; the final non-CDATA step collapses only #x20. Independently violates Name Token, not merely the standalone VC.'
        }]
    elif suffix == '14':
        CURATED_NAMED[case_id]['AdditionalRules'] = [{
            'Kind': 'VC', 'Key': 'elementvalid', 'Expectation': 'constraint-violated',
            'Rationale': 'Root has children content. Its CDATA sections contain whitespace character data but cannot match S; Element Valid clause 2 permits only matching children interspersed with S, comments and PIs. Child itself permits its text via (#PCDATA). Independent of the standalone VC.'
        }]


# Original P32: lexical SDDecl is independent of standalone validity.
for suffix, category, sha, rationale, companion in (
    ("n01", "not-wf", "f86253c03a72536b807b4a78c75bcbcc477e10df205c202c54e25fcaed6017c6",
     "The SDDecl lacks required leading S between version=\"1.0\" and standalone.",
     None),
    ("n02", "not-wf", "d380ec14ba227da4a9e0ae7e0f2d7e6ab07f92cc8f0a2e4e32c995ed0f3169b5",
     "standalone\"yes\" lacks Eq.",
     None),
    ("n03", "not-wf", "0e7a8fc4eb8405244cbae0503957fa1e8317ca5eda4b988463e860f7684f3bfb",
     "Standalone has the wrong case for the exact standalone keyword.",
     None),
    ("n04", "not-wf", "cdcfd94fb6f65a2944f854609ae4682d13a3a2b3d349d9bd0422161ccd5e398c",
     "The value Yes is neither yes nor no.",
     None),
    ("n05", "not-wf", "a98709ce354f1d7b2d4e1c1fa693ceec87d4391a6f8afa67c71c285cb85f75f7",
     "The value YES is neither yes nor no.",
     None),
    ("n06", "not-wf", "d450a345d744d42e956189fcb6982809a546aa9a354b2f0028ccf2d0b3f18ab0",
     "The value No is neither yes nor no. The later, otherwise legal doctype names the actual ibm32n06.dtd; that DTD declares animal EMPTY and is unrelated to the earlier lexical defect.",
     {"Member":"xmlconf/ibm/not-wf/P32/ibm32n06.dtd","Bytes":23,"Sha256":"6db04a815bba17adb86612993c056663ee924de096f84a18198558b247416dfa"}),
    ("n07", "not-wf", "f8ec4c340e4a297ed859d3ca12e2312963338bb2d2d0cb2742d1934dbf9d93da",
     "The value NO is neither yes nor no. The later, otherwise legal doctype shares ibm32n06.dtd (not ibm32n07.dtd); it declares animal EMPTY and is unrelated to the earlier lexical defect.",
     {"Member":"xmlconf/ibm/not-wf/P32/ibm32n06.dtd","Bytes":23,"Sha256":"6db04a815bba17adb86612993c056663ee924de096f84a18198558b247416dfa"}),
    ("n08", "not-wf", "88068513cf7df6fba54916486bdc8f4317c138cbf735d6a78235a1b31c527ce9",
     "standalone\"Yes\"= places Eq after the quoted value instead of before it; Yes also has the wrong case.",
     None),
    ("n09", "not-wf", "caa83b015f5364d9925afe51a87ca80dcc840679611e87cd1c7708089751dbc5",
     "standalone=\"yes\" satisfies [32]. &animal_content; refers to an internal general entity declared only in the external subset, not an external general entity. With standalone=yes this violates WFC Entity Declared and the separate standalone VC.",
     {"Member":"xmlconf/ibm/not-wf/P32/ibm32n09.dtd","Bytes":51,"Sha256":"f3f1fae9cb9ff9eb4623a39bb3de1bc54587f936203cae6028f04087be64a127"}),
    ("v01", "valid", "104eb871d9eebf78d25cb7832006955e99df9487556fdbc6e00b866c5afdc764",
     "standalone=\"no\" satisfies [32]. The external DTD declares animal EMPTY and color CDATA #FIXED \"yellow\", omitted on animal; no permits the external default. Historical OUTPUT supplies color=\"yellow\".",
     {"Member":"xmlconf/ibm/valid/P32/ibm32v01.dtd","Bytes":70,"Sha256":"40d0c898a768a5b7a7d7caadc77c26be93b046a49ef0d3457a974277b3a30707"}),
    ("v02", "valid", "69e53f0f624f91b591606620f184139c8500a7633b24c7e65132364d87d25843",
     "standalone=\"no\" satisfies [32]. The external DTD declares animal (#PCDATA) and internal general entity animal_content, referenced in the instance. The declaration is external, not the entity replacement source; no permits this dependency. Historical OUTPUT contains This is a yellow tiger.",
     {"Member":"xmlconf/ibm/valid/P32/ibm32v02.dtd","Bytes":78,"Sha256":"191b66bf823775b8119787bdfc087b9a66b5e97221eeeed4379d4bd4f1da8c6f"}),
    ("v03", "valid", "f0b3359428bdd34b08dc8fd533d8516ea0b209e3283df0c11cb97b9e0e1d033c",
     "standalone=\"no\" satisfies [32]. Despite the catalog normalization label, the original animal has no class attribute; the external DTD declares class CDATA #FIXED \"&#41;\". This is a character-reference default yielding ), not tokenized attribute trimming. Historical OUTPUT supplies class=\")\".",
     {"Member":"xmlconf/ibm/valid/P32/ibm32v03.dtd","Bytes":69,"Sha256":"7312c71ade6781fb0f9275af6dd2bd167340404402d8bd5adf933b914173a425"}),
    ("v04", "valid", "6d41fb6472502f50fdc8198c96f0d5849e820282e43a1deee7f50bd5a5991bc3",
     "standalone=\"no\" satisfies [32]. The external DTD declares animal (#PCDATA|a)*, a EMPTY and xml:space (default|preserve) with default preserve. Instance text and whitespace surround a; this is mixed, not element-only content. Historical OUTPUT supplies xml:space=\"preserve\" and retains whitespace.",
     {"Member":"xmlconf/ibm/valid/P32/ibm32v04.dtd","Bytes":110,"Sha256":"9e93c03089b2f38ee45bebfa304c0f5c57274843a8987c3609a0aaa9ea6be410"}),
):
    case_id = f'ibm-{category}-P32-ibm32{suffix}.xml'
    uri = f'{category}/P32/ibm32{suffix}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'parameter' if category == 'valid' or suffix == 'n09' else 'none',
             'SECTIONS': '2.9'}
    if category == 'valid':
        attrs['OUTPUT'] = f'valid/P32/out/ibm32{suffix}.xml'
    pin = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '32',
        'Expectation': 'production-violated' if category == 'not-wf' and suffix != 'n09' else 'production-satisfied',
        'RequiredCompanions': [companion] if companion else [],
        'Rationale': rationale + ' Static original-byte relevance only; no parser, resource resolution, validation, output comparison or native conformance credit.'
    }
    if category == 'valid' or suffix == 'n09':
        pin['AdditionalRules'] = [{
            'Kind': 'VC', 'Key': 'vc-check-rmd',
            'Expectation': 'constraint-violated' if suffix == 'n09' else 'constraint-satisfied',
            'Rationale': rationale + ' Only the standalone VC is judged, not overall validity or runtime behavior.'
        }]
    if suffix == 'n09':
        pin['AdditionalRules'].append({
            'Kind': 'WFC', 'Key': 'wf-entdeclared', 'Expectation': 'constraint-violated',
            'Rationale': 'With standalone=yes, the content reference requires a declaration outside the external subset and parameter entities. animal_content is declared only in ibm32n09.dtd; lexical [32] remains satisfied.'
        })
    CURATED_PRODUCTIONS[case_id] = pin


# Section 2.12 explicitly removes [33]-[38]; these are historical labels only.
for production, sha, value, label in (
    ('33', 'a655cd9489d8ff5061f462c92350f1dc05a10e39a8b171b828791da67c08c8d1', 'en-US', 'LanguageID with Langcode - Subcode'),
    ('34', '6fea0d7a64018baa4f68153c2941be533848822e011b52861a2bed1d407bbfad', 'en-US', 'Duplicate Test as ibm33v01.xml'),
    ('35', '409b935f96467c44abcc9f9f8e47235467ceec7170f3675dd8d0c264d699986c', 'en', 'ISO639Code'),
    ('36', '1c6cc77a2db31f102d8ead462cdee4fced4e528204556d064c4bbcf1a2d5fc0d', 'i-BS-ABCD', 'IanaCode'),
    ('37', '0ba7b30cde568691a15bf0871e24dc7a092cf4c2cfd922e1a3f17d41dfee26c1', 'x-uk-eng', 'UserCode'),
    ('38', '70414632c8ca69d50602787414aec20b92d8042fc0a5bf59fff1610c02b5e58c', 'en-USa', 'SubCode'),
):
    case_id = f'ibm-valid-P{production}-ibm{production}v01.xml'
    uri = f'valid/P{production}/ibm{production}v01.xml'
    rationale = (
        f'Historical P{production} label: {label}. XML10-ed5 section 2.12 explicitly states that productions 33 through 38 have been removed; no current production key is inferred from this label. '
        f'The actual book attribute xml:lang="{value}" matches [41] Attribute and its quoted value matches [10] AttValue. '
        'The internal <!ATTLIST book xml:lang CDATA #REQUIRED> matches [52]/[53], with CDATA [54]/[55] and #REQUIRED [60]. '
        'book is declared ANY. Historical OUTPUT retains the literal attribute and text; P33 also has a trailing comment absent from OUTPUT, while P34 is labeled a duplicate but has distinct source bytes. '
        'No current BCP47 validity, registration, language behavior, parser, validation, output comparison or native conformance credit is inferred.'
    )
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri, 'Catalog': 'xmlconf/ibm/ibm_oasis_valid.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': 'valid', 'ID': case_id,
                              'ENTITIES': 'none', 'SECTIONS': '2.12',
                              'OUTPUT': f'valid/P{production}/out/ibm{production}v01.xml'},
        'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '41', 'Expectation': 'production-satisfied',
        'RequiredCompanions': [], 'Rationale': rationale,
        'AdditionalRules': [{'Kind': 'production', 'Key': key,
                             'Expectation': 'production-satisfied', 'Rationale': rationale}
                            for key in ('10', '52', '53', '54', '55', '60')]
    }


# E2 cites an erratum, not a production or named VC. Keep the two judgments separate.
for suffix, production, token, sha in (
    ('a', '59', 'Nmtoken', '8b7c9dc1fb615accc8e8af901de6714398dd2440fded8ba7e8af13a2004b974f'),
    ('b', '58', 'Name', '91a6613350270bd29faac8c40f584dec935bc738bd7fa4017a1f8cec4c821552'),
):
    case_id = f'rmt-e2e-2{suffix}'
    filename = f'E2{suffix}.xml'
    CURATED_NAMED[case_id] = {
        'Member': 'xmlconf/eduni/errata-2e/' + filename,
        'Catalog': 'xmlconf/eduni/errata-2e/errata2e.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'XML1.0-errata2e', 'SECTIONS': 'E2',
                              'URI': filename, 'ID': case_id, 'TYPE': 'invalid'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': 'NoDuplicateTokens',
        'Expectation': 'constraint-violated',
        'Rationale': 'The attribute declaration repeats one in (one|one), even though the instance omits the attribute.',
        'AdditionalRules': [{'Kind': 'production', 'Key': production, 'Expectation': 'production-satisfied',
                             'Rationale': f'Both alternatives are legal {token} tokens. Their repetition violates validity, not the list grammar.'}]
    }


# Errata errors are prose requirements, not failed grammar or named constraints.
for number, sha, key, rationale, recommendation_anchors in (
    ('34', '17f5638ff6b2da0c01729b41e708f7fc98fc29034ecd31afa1336751a9a77312', '49',
     'Unused bar has (foo|foo): either occurrence can match the same foo. The choice is not malformed [49]; section 3.2.1 calls this a compatibility error even without a bar instance. This is separate from the adjacent Proper Group/PE Nesting MUST and the interoperability guidance on PE replacement text inside groups; no parameter entity occurs here. Error reporting/recovery is MAY under dt-error, not mandatory fatal rejection from TYPE=error. Appendix E explains determinism but is non-normative. No syntax satisfaction or violation credit is claimed.',
     ('sec-element-content', 'dt-compat', 'dt-error', 'vc-PEinGroup', 'determinism')),
    ('55', '39d1a22f07a8cb4557b9687edcc71347f6aa1ad482bc2e11be2cd0c1d9ceed29', '9',
     'Unused e has EntityValue "an &unparsed; entity". Section 4.4.7 MUST bypass the raw general reference, leaving &unparsed; in replacement text. Its actual forward target is the later unparsed SYSTEM "xyzzy" NDATA gif declaration, not e or the notation. Section 4.4.9 calls this an error in EntityValue; the content-reference Parsed Entity WFC (textent) must not be misattributed as a content violation here: <foo/> never references e. NOTATION gif SYSTEM "file:///usr/X11R6/bin/xv" is a notation identifier, not evidence of retrieval. No syntax satisfaction or violation credit is claimed.',
     ('bypass', 'error', 'textent', 'dt-error', 'Notations')),
):
    case_id = 'rmt-e2e-' + number
    filename = 'E' + number + '.xml'
    CURATED_NAMED[case_id] = {
        'Member': 'xmlconf/eduni/errata-2e/' + filename,
        'Catalog': 'xmlconf/eduni/errata-2e/errata2e.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'XML1.0-errata2e',
                              'SECTIONS': 'E' + number, 'URI': filename,
                              'ID': case_id, 'TYPE': 'error', 'ENTITIES': 'none', 'NAMESPACE': 'yes'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': 'related-prose-error', 'RequiredCompanions': [],
        'RecommendationLinks': ['https://www.w3.org/TR/2008/REC-xml-20081126/#' + anchor
                                for anchor in recommendation_anchors],
        'Rationale': rationale + ' Static original-byte relevance only; no parser, validation, retrieval, output-comparison or execution verdict. Catalog OUTPUT is absent, hence historical OUTPUT is null.'
    }


# uri01: the fragment prohibition is prose, not an ExternalID syntax failure.
CURATED_NAMED['uri01'] = {
    'Member': 'xmlconf/sun/not-wf/uri01.xml',
    'Catalog': 'xmlconf/sun/sun-error.xml',
    'CatalogAttributes': {'URI': 'not-wf/uri01.xml', 'ID': 'uri01', 'TYPE': 'error',
                          'SECTIONS': '4.2.2 [75]', 'ENTITIES': 'none',
                          'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'},
    'Sha256': 'a697f85a643977285eba15cd4d886480f6d1709c2c2edc58484262bd2c7dfa36',
    'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '75',
    'Expectation': 'related-prose-error', 'RequiredCompanions': [],
    'RecommendationLinks': ['https://www.w3.org/TR/2008/REC-xml-20081126/#' + anchor
                            for anchor in ('NT-SystemLiteral', 'NT-ExternalID', 'dt-sysid', 'dt-error')],
    'Rationale': 'The unused external parsed general entity foo has SYSTEM "foo#bar". '
                 'The quoted literal has the spelling allowed by [11] SystemLiteral and '
                 'SYSTEM plus whitespace plus that literal has the spelling of [75] ExternalID; '
                 'the fragment prohibition is instead the section 4.2.2 prose error at dt-sysid. '
                 'Under dt-error detection/reporting and recovery are MAY, not mandatory fatal rejection. '
                 'The instance is only <root/> and never references foo. No retrieval or companion '
                 'is inferred from foo#bar. Catalog TYPE=error is preserved; OUTPUT is absent, '
                 'hence historical OUTPUT is null. Static original-byte relevance only; no syntax '
                 'satisfaction or violation credit, validity, parser, output-comparison or execution verdict.'
}


# Sun originals: effective catalog defaults, with primary named VC relevance only.
SUN_ELEMENT_FIXTURES = (
    ('dtd01', 'inv-dtd01', '3.2.2', 'ec108f2ffbfed89b97356b0c298fe5db9fdaf14188a5907a2fc506783ddb2c22', 'vc-MixedChildrenUnique',
     'Unused y declares (#PCDATA|x|x)*: x repeats in one mixed-content declaration; instance use is not required.'),
    ('dtd02', 'inv-dtd02', '4.2.2', '5ea743343573592a4212bcaf03eb7b00680ff4ae6359e0a17cb96ba16fbbdef3', 'not-declared',
     'The unused unparsed entity Brittannica has NDATA Encyclopaedia, but no notation Encyclopaedia is declared. This is Notation Declared, not the NOTATION attribute constraint; SYSTEM "http://www.eb.com" supplies no retrieval or companion requirement.'),
    ('dtd03', 'inv-dtd03', '3', '69abaece237af5fe7ccb8e66da3121184300f8afe9c66d7f7a3a128bd67340c4', 'elementvalid',
     'Element Valid clause 2: violation requires (a,a,a,b), but its children are a,a,b, missing the third required a before b.'),
    ('el01', 'el01', '3', '196c6091c5487c901eec5543ca078f387d818a59c4a68ccbb1d3977943d37379', 'elementvalid',
     'Element Valid clause 4: root is ANY but its undeclared child type has no declaration. The undeclared element itself also fails the opening requirement for a matching element declaration; ANY does not waive either requirement.'),
    ('el02', 'el02', '3', '487df76534f0f6f284de08a9987a20de1e191efc19e3b9940fcce2acfac0e957', 'elementvalid',
     'Element Valid clause 1: the outer root is EMPTY but contains a recursive root child. The empty inner root does not excuse the outer content.'),
    ('el03', 'el03', '3', '72827184fcd077b837283624fbb01a01ec691a6cc3e44aa1018a07aa205110c8', 'elementvalid',
     'Element Valid clause 3: root permits (#PCDATA|root)*, not its exception child. exception is declared (#PCDATA) and contains text; the violation is disallowed mixed-content membership, not an undeclared child.'),
    ('el04', 'el04', '3.2', 'af04a6278f2c0e50bdcdaa0904c39d837ad651f968e6804a75d9a56308637510', 'EDUnique',
     'exception is declared twice with identical (#PCDATA) models. The type is unused by <root/>, but duplicate declarations still violate Unique Element Type Declaration.'),
    ('el05', 'el05', '3.2.2', '3326bfe8c7b7d6ef217c16bd48bf5f06b86967c3658b6d10405773f2951a6a4a', 'vc-MixedChildrenUnique',
     'root repeats repeat-till-done in (#PCDATA|repeat-till-done|repeat-till-done)*. The empty instance and the separate declaration of that child type do not excuse duplicate mixed-content names.'),
    ('el06', 'el06', '3', 'e6a79a3d3d487c6724065dfd04f44084e809ff4b8ae6d4954390988834c91ab5', 'elementvalid',
     'Element Valid clause 1: root is EMPTY but contains &amp;, whose replacement supplies an ampersand character. EMPTY forbids even entity references, including predefined ones; expansion does not make the content empty.'),
)
for filename, case_id, section, sha, key, rationale in SUN_ELEMENT_FIXTURES:
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/sun/invalid/{filename}.xml',
        'Catalog': 'xmlconf/sun/sun-invalid.xml',
        'CatalogAttributes': {'URI': f'invalid/{filename}.xml', 'ID': case_id,
                              'SECTIONS': section, 'TYPE': 'invalid', 'ENTITIES': 'none',
                              'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': key,
        'Expectation': 'constraint-violated', 'RequiredCompanions': [],
        'Rationale': rationale + ' Static original-source relevance only; no parser execution, diagnostic, retrieval, output comparison or repair credit.'
    }


# Sun optionality originals: finite child-count judgments, not validation.
SUN_MODEL_FIXTURES = (
    ("optional01", "invalid", "644110e8868b76a5cd44f8a77eec03ced8cd422c269d4d1a0a52837709c83eb4",
     "Element Valid clause 2: once (e) contains 0 e children, not the required one."),
    ("optional02", "invalid", "4d0912e441ac7a98b5525680435b46e5807e821227781380b6f517afc61e903f",
     "Element Valid clause 2: once (e) contains 2 e children, not the required one."),
    ("optional03", "invalid", "d34ab0cb84683988e772f7abfa821c92343654ed186c81033c487a9134cce934",
     "Element Valid clause 2: twice (e,e) contains 0 e children, not the required two."),
    ("optional04", "invalid", "1aefad66d1cf912e73dd819b8c8483470ddb514f948e6d15a530eebcd22ee310",
     "Element Valid clause 2: twice (e,e) contains 3 e children, not the required two."),
    ("optional05", "invalid", "2a4d170168907b86f895143c076e1689f78e831af29d5a1f4eec63919cbd13e1",
     "Element Valid clause 2: once-or-twice-a requires one or two e children but contains zero e children."),
    ("optional06", "invalid", "fac4d2fcaadd51060083c18049073901078b104187eef6c5acd908dc9aa006a2",
     "Element Valid clause 2: once-or-twice-b requires one or two e children but contains zero e children."),
    ("optional07", "invalid", "5b14c09650280d8b28d6929e62db0453ebfce3268d442d0f08ded53784936bee",
     "Element Valid clause 2: once-or-twice-c requires one or two e children but contains zero e children."),
    ("optional08", "invalid", "119eb98f6e4d1038c89ead657bd59aa7966b0cd24f90aa548f9a755de9cb51fd",
     "Element Valid clause 2: once-or-twice-d requires one or two e children but contains zero e children."),
    ("optional09", "invalid", "e491625df87bb0504dc549f988c65af65ab8157a3d94eaf540656479a2565e33",
     "Element Valid clause 2: once-or-twice-e requires one or two e children but contains zero e children."),
    ("optional10", "invalid", "f33873b3e749a18761d655628158c57d1d8e1c6ae53f8e7460d35c92290f31bd",
     "Element Valid clause 2: once-or-twice-a requires one or two e children but contains three e children."),
    ("optional11", "invalid", "0716908b74ade2399c58c5f8c623ccee84d5507e15fb474c731e9964b7f81d3a",
     "Element Valid clause 2: once-or-twice-b requires one or two e children but contains three e children."),
    ("optional12", "invalid", "777220921709d22e9446b0a57086d982acea0ebe60293d8abc27ac67c020bc0c",
     "Element Valid clause 2: once-or-twice-c requires one or two e children but contains three e children."),
    ("optional13", "invalid", "6e7b9aa47cbacf9e511dd95ce82655c6fe240cbbccde64fe3df37302713a0edd",
     "Element Valid clause 2: once-or-twice-d requires one or two e children but contains three e children."),
    ("optional14", "invalid", "5660bd228d737cfcd7936711dbcb5aa6649e38de9c39c98c63db7f73b43f71be",
     "Element Valid clause 2: once-or-twice-e requires one or two e children but contains three e children."),
    ("optional20", "invalid", "be358aef0fc8d0003d08b94975552b1b2f9f879bbe0c4903ced69288c7c84f7c",
     "Element Valid clause 2: once-or-twice-a requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more."),
    ("optional21", "invalid", "3242bf6efd4d81b484aace203b71ec5f3658326ab8a13242468b46d69edcac96",
     "Element Valid clause 2: once-or-twice-b requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more."),
    ("optional22", "invalid", "958468f866a048711f090024f34169655f1b2da97085e58a1ba7f4afa65a1979",
     "Element Valid clause 2: once-or-twice-c requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more."),
    ("optional23", "invalid", "7c19461d7e07fa12fdf089a720f980e9e151ed1aa76b3f168fa42c469d342dab",
     "Element Valid clause 2: once-or-twice-d requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more."),
    ("optional24", "invalid", "8cef6c260e36c21c68a096850e5f3cf94e20c7dcf94b746a78cd77530d2becff",
     "Element Valid clause 2: once-or-twice-e requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more."),
    ("optional25", "invalid", "dbcd706f6c31d13f656feb03132315f92e01c4a3caeaddf264063b017332955c",
     "Element Valid clause 2: once-or-twice-e requires one or two e children but contains zero e children and non-S text \"No text allowed!\". The catalog says one or more elements; the actual model allows only one or two e children."),
    ("optional", "valid", "2d2a546e64b11b53c548c0b798d90d027c38a33b1f9938155f66b5ebe2cf55c8",
     "Element Valid clause 2, scoped to actual instances: once has one e; twice has two e; each once-or-twice-a through -e occurs with one and two e; each once-or-more-a through -e occurs with one, two, three and four e. These finite multiplicities match their models, not a validation result."),
)
for case_id, category, sha, rationale in SUN_MODEL_FIXTURES:
    valid = category == 'valid'
    uri = category + '/' + case_id + '.xml'
    CURATED_NAMED[case_id] = {
        'Member': 'xmlconf/sun/' + uri,
        'Catalog': 'xmlconf/sun/sun-' + category + '.xml',
        'CatalogAttributes': {
            'URI': uri, 'ID': case_id, 'TYPE': category, 'ENTITIES': 'parameter',
            'SECTIONS': '3 3.2.1 [47]' if valid else '3',
            'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes',
            **({'OUTPUT': 'valid/out/optional.xml'} if valid else {})
        },
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': 'elementvalid',
        'Expectation': 'constraint-satisfied' if valid else 'constraint-violated',
        'RequiredCompanions': [{
            'Member': 'xmlconf/sun/valid/dtdtest.dtd', 'Bytes': 1305,
            'Sha256': 'dfd10011cb7ed9945fc5942d077b6822c34ddc3b74f9305cf469660be812e487'
        }],
        'Rationale': rationale + ' Root ANY does not relax descendant models. '
        'The relative system literal resolves statically to the pinned external subset; '
        'embedded parameter-entity references in declarations are permitted there, '
        'unlike the internal-subset restriction. Disallowed examples occur only in comments. '
        'No parser, resolver, validation, output equality, canonical form or processing claim.'
    }


# E15 originals: explicit catalog categories and independent Fifth Edition VC judgments.
ELEMENTVALID_FIXTURES = (
    ('a', 'invalid', '809f059232c1a694b91da30c23ee993eedd87fb5bd4d824440db8bcbd3992452', 'constraint-violated',
     'foo is EMPTY but contains &empty;. Even an entity reference with empty replacement text is forbidden in EMPTY content.'),
    ('b', 'invalid', '43e178b6a6a9f26be8bc2716177a22b2f4b48c69490d78c44b33d13bb1cd3fa4', 'constraint-violated',
     'foo is EMPTY but contains a comment; EMPTY permits no content, including comments.'),
    ('c', 'invalid', 'b11097414dcfffc808923f0346b416867ec1f5f77639c62b5b9389711d65dfc3', 'constraint-violated',
     'foo is EMPTY but contains <?pi xxx?>; processing instructions are forbidden in EMPTY content.'),
    ('d', 'invalid', '1fcdbec46ddceaf6458e17413513cbff892d011afa8d2ba9f6245a0c9945c675', 'constraint-violated',
     'foo is EMPTY but contains a literal space; even S is forbidden in EMPTY content.'),
    ('e', 'valid', '05482fd04cd5644212186a938e3fa058f87fbdb98fb1026f7c454b0876820b3b', 'constraint-satisfied',
     'foo has children model (foo*); &space; has literal-space replacement text matching S between the two matching foo children.'),
    ('f', 'valid', '2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e', 'constraint-satisfied',
     'foo has children model (foo*); &#32; in the internal entity value is expanded at declaration time, so &space; supplies replacement text matching S between matching foo children.'),
    ('g', 'invalid', '5f3a35757058984efb8d664c9d3a7d13c9fcb998d0f7968a9ea575d46bffafdc', 'constraint-violated',
     'foo has children model (foo*); direct &#32; between foo children is a character reference, not S, despite expanding to a space.'),
    ('h', 'invalid', 'a6fc844add6b6483a3108fde489e64f1f1475b69764b600a02ae81362cf32003', 'constraint-violated',
     'foo has children model (foo*); entity value &#38;#32; yields replacement text &#32;, a character reference rather than S, so &space; is forbidden between foo children.'),
    ('i', 'valid', 'eb0ef2b234172fc742394aeb19e8a8b32114429a455f34906f4e501338a0c37d', 'constraint-satisfied',
     'foo has children model (foo*); the two foo children match and a comment is permitted between them.'),
    ('j', 'valid', 'c423aafbcb6b496831982bae25ed42da638df061beb7977c8200bf2239c0f1ca', 'constraint-satisfied',
     'foo has children model (foo*); the two foo children match and <?pi xxx?> is permitted between them.'),
    ('k', 'valid', '9eca4be6ad8ff8cd2c629c864b49000fc97fe61e89bc9b4cbf8faef3f83cc2b9', 'constraint-satisfied',
     'Literal (PCDATA|foo)* is a children model: PCDATA is a Name, not #PCDATA or Mixed. The two foo children match and the intervening comment is permitted.'),
    ('l', 'valid', '95512e4410eb83e02c0463cb4daaa233b6ef10eb8ac59e813a97a8ccd9952769', 'constraint-satisfied',
     'Literal (PCDATA|foo)* is a children model: PCDATA is a Name, not #PCDATA or Mixed. The two foo children match and the intervening <?pi xxx?> is permitted.'),
)
for suffix, category, sha, expectation, rationale in ELEMENTVALID_FIXTURES:
    filename = f'E15{suffix}.xml'
    case_id = f'rmt-e2e-15{suffix}'
    CURATED_NAMED[case_id] = {
        'Member': 'xmlconf/eduni/errata-2e/' + filename,
        'Catalog': 'xmlconf/eduni/errata-2e/errata2e.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'XML1.0-errata2e', 'SECTIONS': 'E15',
                              'URI': filename, 'ID': case_id, 'TYPE': category},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': 'elementvalid',
        'Expectation': expectation, 'Rationale': rationale
    }


for suffix, category, sha, expectation, rationale in (
    ('a', 'valid', '9d506f065f8d84998201c4d1e0b0c22e85e0815bdfe352bf8c72bf540b85e7d3', 'constraint-satisfied',
     'The unused ENTITY default undeclared is a Name. Section 3.3.2 does not require an unused default to denote a declared unparsed entity.'),
    ('b', 'invalid', 'ab2d9ef48f4e3d788cbb07dc48a40bb5824db19b1dc86d0c496148d236c13211', 'constraint-violated',
     'The unused ENTITY default 7 is not a Name. An explicit instance attribute does not excuse the declaration syntax constraint.'),
):
    filename = f'E9{suffix}.xml'
    case_id = f'rmt-e2e-9{suffix}'
    CURATED_NAMED[case_id] = {
        'Member': 'xmlconf/eduni/errata-2e/' + filename,
        'Catalog': 'xmlconf/eduni/errata-2e/errata2e.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'XML1.0-errata2e', 'SECTIONS': 'E9',
                              'URI': filename, 'ID': case_id, 'TYPE': category},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': 'defattrvalid',
        'Expectation': expectation, 'Rationale': rationale,
        'AdditionalRules': [{'Kind': 'VC', 'Key': 'entname', 'Expectation': 'constraint-satisfied',
                             'Rationale': 'The explicit foo attribute bar="declared" names the unparsed entity declared with NDATA gif; the default is not used.'}]
    }



# IBM P56 originals: lexical keywords and scoped validity are independent.
for suffix, sha, rationale, constraints in (
    ('n01', 'de7d83c846fd10dbdba76f583afa81c8aa0b7b7f9da7293f39413ba88b184f0c',
     "The unused a declaration spells id, not an exact [56] keyword; unused declarations still require legal syntax.", []),
    ('n02', '8a5526ed574a47f5e48f24c6f580d959118441fd923024f31478f9d8333ca0fc',
     "The unused a declaration spells Idref, not an exact [56] keyword; unused declarations still require legal syntax.", []),
    ('n03', '79ca795c09d5382b3678a33ddd973b595a4a5a7cb43da895d6c4f74b471b6969',
     "The unused a declaration spells IdRefs, not an exact [56] keyword; unused declarations still require legal syntax.", []),
    ('n04', '2c11105a51b174dd1055f70f4cfbc2adccabb21bd3b0a04fed8f8227cdfa6226',
     "The unused a declaration spells EntitY, not an exact [56] keyword; unused declarations still require legal syntax.", []),
    ('n05', '82cbd9c5b49c5d1d8e37c88932e9532318cb5b7b318ce4f0d1f64f96dc26204c',
     "The unused a declaration spells nmTOKEN, not an exact [56] keyword; unused declarations still require legal syntax.", []),
    ('n06', 'd0f05b98cf6815c51d62acce0174d249eb38fac3b7aa6a2f8e195c577d3c450a',
     "The unused a declaration spells NMtokens, not an exact [56] keyword; unused declarations still require legal syntax.", []),
    ('n07', '3e57ce9626f9671996cba6714b74485e00353bf6d1bb12be405e7ab5f3a792e0',
     "The unused a declaration spells #ID, not an exact [56] keyword; unused declarations still require legal syntax.", []),
    ('i01', '26aa4b7221163e858604ae1f81168a5090d09e1f8b2b0b79c675d56660690d51',
     "@c999 is not a Name.", ["id"]),
    ('i02', '93ba9ec9570ccbe50f1354ca81dffeeafe713555446209fe273cdbfc03d9ba9c',
     "Ac999 occurs as two explicit ID values.", ["id"]),
    ('i03', 'af548a90fb254a0141936f7340eed241b25c1863e1dde02ae24b6bc01a663b05',
     "ID has forbidden #FIXED \"AC1999\"; UniqueName is omitted in the instance, not explicitly supplied.", ["id-default"]),
    ('i05', '073686635d3e4e0e0abc25bbf46660662486f496b69c405f180587bea1016485',
     "ID has forbidden literal default \"BOGUS\", even though explicit UniqueName=\"AC1999\" overrides it.", ["id-default"]),
    ('i06', '55f1717be79d219de71280e142118a9880469b865cbe0f175557acf4c5386d2e',
     "Element type a declares two ID attributes first and second; their explicit distinct values do not cure the declaration violation.", ["one-id-per-el"]),
    ('i07', 'e874cd07fe254b096dc0a7d350ceafb329a499607bb5d267c90b7512b427e96a',
     "@456 is not a Name and cannot resolve to the sole ID AC456.", ["idref"]),
    ('i08', '2b245006b69393516dc0d50dd3d60d56ccff6a2c8daaba83297da371b702673a',
     "BC456 is a Name but has no matching ID; the explicit ID is AC456.", ["idref"]),
    ('i09', '393861cbc7c1653b01fb30eb17846e61dc72cc7eb5207ba99316a4ec9f4b148e',
     "AC456 #567 fails Names because #567 is not a Name; explicit IDs are AC456 and BC567.", ["idref"]),
    ('i10', 'a5919fb6f75ca8c80d3b38eceb6c3c2cb88176ee77ef4784ef5d4ba2315c38e8',
     "EF456 DE355 matches Names but neither token matches the explicit IDs BC456 and AC567.", ["idref"]),
    ('i11', '2088d29f148246fe3b0f8fa0d5ff0c99af8ceba7fb03c50a421daaa6c87dc265',
     "ENTITY value \"ima ge\" is not one Name and does not name declared unparsed image. Independently, NDATA gif lacks a notation declaration; this scoped Entity Name verdict is not blanket validity.", ["entname"]),
    ('i13', 'da43c257ae5fe9e5d9c8515760d474923bbbd89ed67d84c594667ae70de28327',
     "parsedentity is a Name but denotes a parsed external entity, not an unparsed entity.", ["entname"]),
    ('i14', '6ec528246ae25fa8fdeb9d58a157575b77d44e9b9b6bf9f46614c1b79656b556',
     "ENTITIES value #image1 @image fails Names and does not identify the declared unparsed image1/image2. Independently, NDATA gif lacks a notation declaration; this scoped Entity Name verdict is not blanket validity.", ["entname"]),
    ('i15', '2bea7adda9eba3e5086f33773d9ec66d2a6cd26138fed3527ed92b5e537c8a9b',
     "image3 image4 matches Names but neither names declared unparsed image1/image2. Independently, NDATA gif lacks a notation declaration; this scoped Entity Name verdict is not blanket validity.", ["entname"]),
    ('i16', '51e3fd150917a79f64f5640f89772cf7121e0e4af6a22352b0421452f74e88b4',
     "parsedentity1 parsedentity2 matches Names but both declarations are parsed, not unparsed entities.", ["entname"]),
    ('i17', '4849f180d87fb180e33883692f551fa59404d354991e183c7711703c6d79d51d',
     "NMTOKEN value \"x : image\" contains spaces, so is not one Nmtoken; colon itself is legal.", ["nmtok"]),
    ('i18', '9a895a40beacdb47919f902f443596aef34671f6bd924b4b9afc0d8ec7a8bf96',
     "NMTOKENS value \"@lang y: #country\" fails Nmtokens because @ and # are excluded; y: is legal.", ["nmtok"]),
    ('v01', '693e2925c66cfbdcde2ef43fb4c4a07139a9111c8b42f1cc5af0f804723f23be',
     "All seven exact keywords are declared on a through g with #IMPLIED; root is empty, so no tokenized attribute values are exercised.", []),
    ('v02', '169222f217e21b251c777118a84d4858e1ea5350039cd3af99e88616c1ba63ab',
     "Explicit AC1999 is a unique Name; declared ID default is #REQUIRED.", ["id","id-default","one-id-per-el"]),
    ('v03', 'e23f097135e6275b15a5f4fcb62387bedae59656e0550b17b8a16204304ec4a2',
     "Explicit AC1999 is a unique Name; #IMPLIED does not mean this attribute is omitted.", ["id","id-default","one-id-per-el"]),
    ('v04', '19e29d15159b30acc0b2f2f1359e4de53b6ebdfe43972884d8efef888a9eb6f0',
     "Explicit Ac999 and BC999 are distinct Names on tokenizer and b.", ["id","id-default","one-id-per-el"]),
    ('v05', '27f4d4d8e1b17052fdd9fa4ed351236f4a804687f0323a9bc4901168cfdd5031',
     "a and b each declare one ID, first and second respectively; explicit AC1999 and CD345 are distinct Names.", ["one-id-per-el","id","id-default"]),
    ('v06', '8b599ebb373e0a0441a9da03d4d283a1bf6e2bfd04655600657da7122751a0ee',
     "Explicit IDREF AC456 is a Name matching explicit ID AC456.", ["idref"]),
    ('v07', '754afd187ff58e17d8c665752a6ead5399352b0f8c283b737cac453b939e17db',
     "Explicit IDREFS AC456 Q123 matches Names and both explicit IDs AC456 and Q123; implied UName is present, not omitted.", ["idref"]),
    ('v08', '45541baacc8196643df2b0df6c6942f05f4fd762956efc0e849a8fad466cc90a',
     "Explicit ENTITY image is a Name denoting declared unparsed image; gif is explicitly declared as a notation.", ["entname"]),
    ('v09', '760543ad58f8c4542b695b93c0b13c274b466b304b3fc557ddb17a4066ff4442',
     "Explicit x:image is a single legal Nmtoken, including its colon.", ["nmtok"]),
    ('v10', '7209f83e6d6a6027604a3c27c9163df6832b08baa4ee9dbbec8e193d9d95317e',
     "Explicit x:lang y:country is a legal Nmtokens list; colons are legal XML NameChar characters.", ["nmtok"]),
):
    category = {'n': 'not-wf', 'i': 'invalid', 'v': 'valid'}[suffix[0]]
    filename = f'ibm56{suffix}.xml'
    case_id = f'ibm-{category}-P56-{filename}'
    attrs = {'URI': f'{category}/P56/{filename}', 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'none', 'SECTIONS': '3.3.1'}
    if category != 'not-wf':
        attrs['OUTPUT'] = f'{category}/P56/out/{filename}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f"xmlconf/ibm/ibm_oasis_{attrs['TYPE']}.xml",
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '56',
        'Expectation': 'production-violated' if attrs['TYPE'] == 'not-wf' else 'production-satisfied',
        'Rationale': rationale + ' Static original-byte review only; no parser, retrieval, output-comparison or validation execution credit.',
        'AdditionalRules': [
            {'Kind': 'VC', 'Key': key,
             'Expectation': 'constraint-violated' if attrs['TYPE'] == 'invalid' else 'constraint-satisfied',
             'Rationale': rationale + ' Scoped XML10-ed5 constraint only, not a whole-document validity or NS10 verdict.'}
            for key in constraints]
    }

# Preserve the existing named primary pin and its additional-cause note.
CURATED_NAMED['ibm-invalid-P56-ibm56i12.xml'].setdefault('AdditionalRules', []).append({
    'Kind': 'production', 'Key': '56', 'Expectation': 'production-satisfied',
    'Rationale': 'The declaration uses the exact ENTITY keyword; notimage lookup and the missing gif notation are separate validity issues.'
})

# Remaining original not-sa catalog entries; TYPE is not inferred from the ID.
for suffix, category, sections, sha, size, companion_sha, kind, key, expectation, rationale, additional in (
    ('002', 'not-wf', '2.6 [17]',
     'fdb66d0e7c565da0482247fa717299f8e90032fb35c01c7e5d5d3c80e199b7dd', None, None,
     'production', '17', 'production-violated',
     'Internal PE e is lexically declared before use; its literal is legal EntityValue. On expansion between declarations, <?xml ...?> has reserved PITarget xml, violating [17]. It is not an initial TextDecl and there is no external companion.', []),
    ('005', 'error', '4.1',
     'd7d9a7f712d012c5e5fe73e00e9471f3c658801618e0445713043c9debe538b5', 31,
     '352b71e6b5af77592424ff2828f232dec44bcd31c680a4bf80484bf79ceb52aa',
     'VC', 'vc-entdeclared', 'constraint-violated',
     'External subset references undeclared PE e; with no standalone declaration this violates VC Entity Declared, not a mandatory well-formedness constraint. Preserve TYPE=error and the actual row disposition; nonvalidating observations do not prove validity.',
     [{'Kind': 'production', 'Key': '69', 'Expectation': 'production-satisfied',
       'Rationale': 'The literal %e; is lexically well-formed PEReference; declaration lookup is the separate validation-only VC.'}]),
    ('007', 'not-wf', '4.3.2 [79]',
     '8d7dfd7e48e0137737b830e16c37633e1993b770fddbf0259ff8cf2514367511', 47,
     '203ae5ceb7512616d3cc440d6d19f6c541a3d863f329955530d536305659cfe8',
     'WFC', 'ExtSubset', 'constraint-violated',
     'The SYSTEM resource is the external subset, not an external general parsed entity. Its nested DOCTYPE cannot match extSubset [30]/extSubsetDecl [31], violating WFC External Subset. Raw [79] is retained as historical citation data.',
     [{'Kind': 'production', 'Key': key, 'Expectation': 'production-violated',
       'Rationale': 'Nested DOCTYPE is not a permitted external-subset declaration; raw [79] does not identify this grammar.'} for key in ('30', '31')]),
    ('008', 'not-wf', '4.1 [69]',
     '0a50276e3dbe8463df8e057685a7380dadf192e06bd2d6b273693c559772908f', 40,
     '985359d0915b44c55350887280f687f0486eccdb207ad062fa7c1f645fd2f9ce',
     'production', '9', 'production-violated',
     'The bare % in double-quoted EntityValue "100%" is excluded by [9] and is not a PEReference matching [69]. Raw [69] remains untouched; this is an EntityValue syntax violation.', []),
    ('009', 'not-wf', '2.8',
     '1988a52dbd0fde9911fd29f452cd84fa3946c24428de5936b23e535ba6db1c8a', 53,
     'a02ebed63d6eac9f7ac391fa6e9ab00c17b62930c7eedf2e36a485781b707331',
     'WFC', 'PE-between-Decls', 'constraint-violated',
     'Internal PE e is referenced between declarations in the external subset. Its replacement <!-- (with inclusion padding) is not a complete extSubsetDecl [31]; the following physical --> lies outside the replacement. WFC PE Between Declarations requires the replacement itself to match extSubsetDecl, not a substituted VC.',
     [{'Kind': 'production', 'Key': '31', 'Expectation': 'production-violated',
       'Rationale': 'The PE replacement contains only a comment opener, not a complete markup declaration matching extSubsetDecl.'}]),
):
    case_id = f'not-wf-not-sa-{suffix}'
    pins = CURATED_PRODUCTIONS if kind == 'production' else CURATED_NAMED
    pins[case_id] = {
        'Member': f'xmlconf/xmltest/not-wf/not-sa/{suffix}.xml',
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': category, 'ENTITIES': 'both', 'ID': case_id,
                              'URI': f'not-wf/not-sa/{suffix}.xml', 'SECTIONS': sections},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': kind, 'Key': key,
        'Expectation': expectation, 'Rationale': rationale,
        'AdditionalRules': additional,
        **({'RequiredCompanions': [{'Member': f'xmlconf/xmltest/not-wf/not-sa/{suffix}.ent',
                                   'Bytes': size, 'Sha256': companion_sha}]} if size is not None else {})
    }


# NS10-ed3 section 3 xmlReserved; raw 2/NE05 are not exact rule citations.
# Keep the original 029 pin unchanged. 034 is a processor obligation, not
# blanket author compliance or an observed acceptance result.
for suffix, category, sha, expectation, rationale in (
    ('027', 'invalid', '37201b398a41bef883c8f058b924a71b0c885f8648d8f78703d97acd78d85ca4', 'constraint-satisfied',
     'Section 3 binds xml implicitly to http://www.w3.org/XML/1998/namespace; xml:lang="en" needs no declaration. This binding judgment is not DTD validity.'),
    ('028', 'invalid', '7ab821f1f5505bb4b177ce3185b4eadb54255f8ca66a0bbba3869c4eaeb42814', 'constraint-satisfied',
     'Section 3 permits the explicit xmlns:xml binding to http://www.w3.org/XML/1998/namespace. This binding judgment is not DTD validity.'),
    ('030', 'not-wf', '91da4d93ff82a6474d76d6fbf018241073676c76caf1d6130bef70f3ef6a4e92', 'constraint-violated',
     'Section 3 prohibits binding another prefix, here yml, to http://www.w3.org/XML/1998/namespace.'),
    ('031', 'not-wf', '61cd2e3484747174488b93231bc7ec23f083e9ea4ef02d1e64b52ca807b2bb81', 'constraint-violated',
     'Section 3 prohibits declaring xmlns even with its predefined namespace name http://www.w3.org/2000/xmlns/.'),
    ('032', 'not-wf', '6512b88f9728d000d2c33daacfd25dab4a043bab4509dd2859a831366b9785ee', 'constraint-violated',
     'Section 3 prohibits declaring xmlns; this declaration also gives it the incorrect namespace name http://example.org/namespace.'),
    ('033', 'not-wf', 'c2eb1ce79f56e54d2f22bcc4d31117936190554ff3a899843bf541772713a92a', 'constraint-violated',
     'Section 3 prohibits binding another prefix, here ymlns, to http://www.w3.org/2000/xmlns/.'),
    ('034', 'invalid', 'f8d035695aeba297ac17252602989eb2f3756b4364ee23d5e9715abf4da80719', 'processor-must-not-treat-as-fatal-error',
     'Section 3 reserves xml2 as a prefix beginning with xml: users SHOULD NOT use it except as defined by later specifications, but processors MUST NOT treat that reserved-prefix use as a fatal error. The original xmlns:xml2="http://example.org/namespace" supplies this processor expectation only, not measured acceptance, DTD validity or blanket author compliance.'),
):
    case_id = f'rmt-ns10-{suffix}'
    CURATED_NAMED[case_id] = {
        'Member': f'xmlconf/eduni/namespaces/1.0/{suffix}.xml',
        'Catalog': 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'NS1.0',
                              'SECTIONS': '2' if suffix == '027' else 'NE05',
                              'URI': f'{suffix}.xml', 'ID': case_id, 'TYPE': category},
        'Sha256': sha, 'Profile': 'NS10-ed3', 'Kind': 'NSC', 'Key': 'xmlReserved',
        'Expectation': expectation, 'Rationale': rationale
    }


# Individually reviewed NS10-ed3 originals; raw section citations stay untouched.
for suffix, sections, category, sha, kind, key, expectation, rationale in (
    ('013', '3', 'not-wf', '13a6b7c98a6234a32cc662a5ed8040c2a9029cbb78bb714c121f1f3776975dda', 'production', '7', 'production-violated', 'Attribute name a:b:attr has two colons; neither QName alternative permits it.'),
    ('014', '3', 'not-wf', '7e6fc99e94f977a932a1e4914306831cc1d47688f3a77c8dab56d7eea77b9137', 'production', '7', 'production-violated', 'Element name foo: lacks the required NCName LocalPart after the colon.'),
    ('015', '3', 'not-wf', '9b7a43c8c2e28a0c596578611d7660535b2da69c8c58a20ae11a6e6248d910ac', 'production', '7', 'production-violated', 'Element name :foo lacks the required NCName Prefix before the colon.'),
    ('016', '2', 'not-wf', '8b79faca6c5bcff48fc9b27ccbadeb79e966d9192a3f2ee5e8815f6666afe124', 'production', '2', 'production-violated', 'Declaration name xmlns: lacks the NCName required after xmlns: by PrefixedAttName.'),
    ('017', '-', 'invalid', '92bc5636cbf15fc1805f9af2cbcb1a5d753c8dac841f7be254dc238eaa71f52c', 'production', '9', 'production-satisfied', 'Element name foo matches UnprefixedName via LocalPart and NCName; no namespace declaration is present. This is not DTD validity.'),
    ('018', '5.2', 'invalid', '7553ea188d8a9f48894513012f470d8ed2708330bacba84617cca20ee41e1a91', 'production', '3', 'production-satisfied', 'Declaration name xmlns matches DefaultAttName. Separately, section 6.2 places the empty-element foo in http://example.org/namespace; production 3 alone proves no scope behavior.'),
    ('019', '4', 'invalid', '30870398793901d9f2bf29afdf1a4d201753806d87b2535d86879dc2b73ac31b', 'NSC', 'nsc-NSDeclared', 'constraint-satisfied', 'Element prefix a in a:foo is declared on that same empty-element tag as http://example.org/namespace.'),
    ('020', '4', 'invalid', '4e2a874b1f498459612513f9f2df2786d5cd1965b39ee255fd744e3b1558ef06', 'NSC', 'nsc-NSDeclared', 'constraint-satisfied', 'Attribute prefix a in a:attr is declared on the containing start-tag as http://example.org/namespace; unprefixed foo needs no prefix declaration.'),
    ('021', '5.2', 'invalid', '2640a64e246c774fbeebb4988cb73614e2585096b08c88c2687ac73ec7c1254e', 'production', '3', 'production-satisfied', 'Both xmlns names match DefaultAttName. Separately, section 6.2 gives outer foo http://example.org/namespace and inner foo no namespace: xmlns="" legally clears the default in its scope. Production 3 alone proves no scope behavior; this is not named-prefix undeclaring.'),
    ('022', '5.2', 'invalid', 'eb1608f45edbe1e891d56ef8d5ed295024003fe58da43cdb3f6c98df4e93b003', 'production', '3', 'production-satisfied', 'Both xmlns names match DefaultAttName. Separately, section 6.2 gives outer foo http://example.org/namespace and inner foo http://example.org/other-namespace, excluding the inner declaration scope from the outer. Production 3 alone proves no scope behavior.'),
    ('023', '2', 'not-wf', '58e0b5ac0bfc7b30302159a3fe634365168bc43db1f9769366ec50ae393013a3', 'NSC', 'nsc-NoPrefixUndecl', 'constraint-violated', 'Inner xmlns:a="" is a named-prefix declaration with an empty value, forbidden in NS1.0. Unlike 021, it is not an empty default namespace declaration.'),
    ('024', '5.1', 'invalid', 'b132e36f940d41123d5588acde29ab7c0bb4a733a0941f71b6527eec3b207cfe', 'NSC', 'nsc-NSDeclared', 'constraint-satisfied', 'Both a:foo elements declare a on their own start-tags: outer http://example.org/namespace, inner http://example.org/other-namespace. Section 6.1 scopes the inner rebinding; neither use is undeclared.'),
    ('025', '4', 'not-wf', '9253b2b7ad5d82698fbaf3aef5f0f31510ce35cab3e596e916ba6f7b8e3d0ec9', 'NSC', 'nsc-NSDeclared', 'constraint-violated', 'Element name a:foo is a syntactically valid QName, but prefix a has no declaration on that tag or an ancestor. This is a binding violation, not a QName syntax violation.'),
    ('026', '4', 'not-wf', 'd3eef8afc317f5e0d90160df2f345c006df9783263a226cfa68c8262fef8692b', 'NSC', 'nsc-NSDeclared', 'constraint-violated', 'Attribute name a:attr is a syntactically valid QName, but prefix a has no declaration on the containing tag or an ancestor. This is a binding violation, not a QName syntax violation.'),
):
    case_id = f'rmt-ns10-{suffix}'
    pins = CURATED_PRODUCTIONS if kind == 'production' else CURATED_NAMED
    pins[case_id] = {
        'Member': f'xmlconf/eduni/namespaces/1.0/{suffix}.xml',
        'Catalog': 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml',
        'CatalogAttributes': {'RECOMMENDATION': 'NS1.0', 'SECTIONS': sections,
                              'URI': f'{suffix}.xml', 'ID': case_id, 'TYPE': category},
        'Sha256': sha, 'Profile': 'NS10-ed3', 'Kind': kind, 'Key': key,
        'Expectation': expectation, 'Rationale': rationale
    }


# Grammar satisfaction after PE inclusion is distinct from the nesting VC.
CURATED_NAMED['invalid-not-sa-022'] = {
    'Member': 'xmlconf/xmltest/invalid/not-sa/022.xml',
    'Catalog': 'xmlconf/xmltest/xmltest.xml',
    'CatalogAttributes': {'TYPE': 'invalid', 'ENTITIES': 'both', 'ID': 'invalid-not-sa-022',
                          'URI': 'invalid/not-sa/022.xml', 'SECTIONS': '3.4 [62]',
                          'OUTPUT': 'invalid/not-sa/out/022.xml'},
    'Sha256': '5b45d40b6e7a1755304337a527d68d9abfee729beec72bc2a31de92c9566f508',
    'Profile': 'XML10-ed5', 'Kind': 'VC', 'Key': 'condsec-nesting',
    'Expectation': 'constraint-violated',
    'RequiredCompanions': [{'Member': 'xmlconf/xmltest/invalid/not-sa/022.ent',
                            'Bytes': 94,
                            'Sha256': '6fc84806256227c30192c09bad189cd9059d9835177565eee909f69eb0b86275'}],
    'Rationale': 'Internal PE e has replacement text INCLUDE[: the inner [ comes from %e;, but <![ and ]]> are physical bytes in the external subset, not in that replacement text. This violates Proper Conditional Section/PE Nesting, a validity constraint requiring validation; no validating execution is claimed.',
    'AdditionalRules': [{
        'Kind': 'production', 'Key': '62', 'Expectation': 'production-satisfied',
        'Rationale': 'After section 4.4.8 PE inclusion with padding, <![ %e; expands to an INCLUDE section with the required inner [ and physical closing ]]>. Its ATTLIST body matches extSubsetDecl, satisfying [62] grammar despite the separate nesting VC violation. Historical OUTPUT <doc a1="v1"></doc> records included defaulting, not validation or a validity verdict; nonvalidating processors may omit external subset processing.'
    }]
}


# End-tag originals: lexical ETag, element completeness and name equality are distinct.
for suffix, category, sha, key, expectation, rationale in (
    ('n01', 'not-wf', 'cb1ac68e7c72dabab5e3fa0e4750307e6f85d285536ec47452b393a738f2817d', '42', 'production-violated', 'Literal </> lacks the Name required by ETag; no pair of end/start Names exists for an unequal-name judgment.'),
    ('n02', 'not-wf', '0edd1b2a26e7a80d8196b2c6a8d29f2508e4e69e84af60da5ebf99e3d5e4e76e', '42', 'production-violated', 'The literal less-than followed by backslash in <\\root> cannot begin ETag or STag: ETag requires </ and backslash cannot start the STag Name. There is no imaginary mismatching end Name.'),
    ('n03', 'not-wf', 'c529dd0dc73dcfaaf13cb8f4856c0e2aca0a8640274906d256312e565d2a3618', '39', 'production-violated', 'The final <root> is a lexically valid nested [40] STag, not malformed [42] ETag. Both root elements remain unclosed at EOF, violating [39] element completeness; no unequal end Name occurs.'),
    ('n04', 'not-wf', '4553f2af64906a33bc7b10f02990059f1a3b5fa897c93d2abc4a7013dbfe140f', '42', 'production-violated', 'Literal </ root> has initial whitespace where ETag requires Name immediately after </; this is syntax, not unequal Names.'),
    ('n05', 'not-wf', '67937ddb9a110fb7a888b113a54a30640424a5a4663aff11df9ea3f923e6e9ea', '42', 'production-violated', 'Literal </root attr1="any"> has an attribute-shaped tail where ETag permits only optional S then >. The root spelling is not an unequal end Name.'),
    ('v01', 'valid', '9d937fc252a71e82bfc4d63c14729e51b436d15e20456689f31049f0155fb33e', '42', 'production-satisfied', 'Literal </c > satisfies ETag: S is permitted after Name and before >. The other original end-tags also match [42]; catalog valid and OUTPUT confer no validity or execution credit.'),
):
    filename = f'ibm42{suffix}.xml'
    case_id = f'ibm-{category}-P42-{filename}'
    uri = f'{category}/P42/{filename}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': f'xmlconf/ibm/{uri}',
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': {'URI': uri, 'TYPE': category, 'ID': case_id,
                              'ENTITIES': 'none', 'SECTIONS': '3.1',
                              **({'OUTPUT': 'valid/P42/out/ibm42v01.xml'} if category == 'valid' else {})},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': expectation, 'Rationale': rationale
    }
CURATED_PRODUCTIONS['ibm-not-wf-P42-ibm42n03.xml']['AdditionalRules'] = [{
    'Kind': 'production', 'Key': '40', 'Expectation': 'production-satisfied',
    'Rationale': 'The final <root> matches STag exactly, opening a nested element; its missing ETag is a separate [39] failure at EOF.'
}]

for suffix, sections, sha, key, expectation, rationale in (
    ('039', '3', 'fa11ba659490a24760aed638ca38eab9b44e3dd769555f0b82c4ea1f0b7250e0', '42', 'production-satisfied', 'Both </aa> and </doc> match ETag syntax. The a/aa inequality is a separate GIMatch WFC violation, not malformed [42].'),
    ('053', '3.1 [42]', '06f37a58e1a949304cd5d79752d3e60faa4557a113a95967498c164a2e511c68', '42', 'production-satisfied', 'Literal </DOC> matches ETag syntax. Case-sensitive doc/DOC inequality violates GIMatch, not [42] lexical grammar; raw [42] remains only the original citation.'),
    ('176', '3 [39]', 'ac4c7634e9a53dce11917f81e6eb4860db982e2a4010a3b1880160541115ef2f', '39', 'production-violated', 'The original ends after <doc> and a newline: no ETag is present. This violates [39] element completeness, not end-name equality or malformed ETag syntax.'),
):
    case_id = f'not-wf-sa-{suffix}'
    CURATED_PRODUCTIONS[case_id] = {
        'Member': f'xmlconf/xmltest/not-wf/sa/{suffix}.xml',
        'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': 'not-wf', 'ENTITIES': 'none', 'ID': case_id,
                              'URI': f'not-wf/sa/{suffix}.xml', 'SECTIONS': sections},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': expectation, 'Rationale': rationale
    }
    if suffix != '176':
        CURATED_PRODUCTIONS[case_id]['AdditionalRules'] = [{
            'Kind': 'WFC', 'Key': 'GIMatch', 'Expectation': 'constraint-violated',
            'Rationale': 'Section 3.1 Element Type Match requires exactly equal Names: ' +
                         ('a differs from aa in <a></aa>.' if suffix == '039' else
                          'doc differs from DOC in <doc></DOC>; comparison is case-sensitive.')
        }]


# Original IBM P60: local DefaultDecl grammar, declaration tails and VCs are separate.
DEFAULTDECL_FIXTURES = (
    ("n01", "not-wf", 258, "2c5a5d01f30a4e80af6f28c3d9a8095a1c48fc6e0919dc89c0e58252bccb940d",
     "#required has wrong case; [60] requires the exact #REQUIRED keyword.",
     None),
    ("n02", "not-wf", 256, "770b5537d022da8c2b75e82f14cbd60c1180eb13eac8b8ab073439c6fa742a2f",
     "#Implied has wrong case; [60] requires the exact #IMPLIED keyword.",
     None),
    ("n03", "not-wf", 258, "9c9fb797b0a93ac68ad339488aabb3d3e52be5cd4324f5e5dd7ac3fa30ddec6e",
     "!IMPLIED is neither #IMPLIED nor a quoted AttValue.",
     None),
    ("n04", "not-wf", 291, "c5045a168d23659096cd8792fb3985479222f93d58b8f381ca2aa56f371b38ac",
     "#FIXED is missing its mandatory following AttValue.",
     None),
    ("n05", "not-wf", 317, "2f6d90e89cca2ba3491c9be4d50fc92a4f900a2551870610f2fe07b8c5e2a6ab",
     "#FIXED\"Introduction\" omits mandatory S between #FIXED and AttValue.",
     None),
    ("n06", "not-wf", 269, "c2beab62f435210cb6011d2402d881361579bca58aec78ad6f3d087e50373f97",
     "\"Introduction\" is a complete legal [60] default. Trailing #FIXED is outside it: [52] AttlistDecl expects a next AttDef beginning with Name or declaration close, not #FIXED.",
     ("production", "52", False)),
    ("n07", "not-wf", 397, "26c66c887f9086dbb4895f1f8e52ada1836b3c50b04a614259f75e05ddf004ab",
     "#REQUIRED is legal [60]. Entity avalue has replacement text <Introduction; the instance chapter=\"&avalue;\" violates WFC CleanAttrVals. Declaration grammar and instance entity use are separate.",
     ("WFC", "CleanAttrVals", False)),
    ("n08", "not-wf", 294, "d75aae29e8bed80e461a4d694d5f1320bd18db21bc765b772e20a3a23abffac9",
     "#REQUIRED is a complete legal [60] default. Trailing #IMPLIED is outside it: [52] AttlistDecl expects a next AttDef beginning with Name or declaration close, not another default keyword.",
     ("production", "52", False)),
    ("i01", "invalid", 472, "49ec141156e8cd5dd11374cb044d90412994bd9af3ffd1792045e60121e667fe",
     "Both declarations use legal #REQUIRED. one explicitly supplies Introduction; two occurs without chapter, violating Required Attribute.",
     ("VC", "RequiredAttr", False)),
    ("i02", "invalid", 443, "b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9",
     "#FIXED \"Introduction\" is legal [60]; explicit one chapter=\"JavaBeans\" differs. The existing primary FixedAttr violation pin is retained unchanged.",
     None),
    ("i03", "invalid", 363, "23c7e6bc1614980330c57860d676dcbf51eb4d389c801f87cdc7f234ea432cb3",
     "Quoted \"c\" is legal AttValue and [60], but is not among (a|b), violating Attribute Default Value Syntactically Correct even though attr is never instantiated.",
     ("VC", "defattrvalid", False)),
    ("i04", "invalid", 346, "45438c75b91b46f1b6c5de8f36cd8859b2fc453bf3390df41664adf5d8e57fc8",
     "Quoted \"@#$\" is legal AttValue and [60], but is not an Nmtoken, violating Attribute Default Value Syntactically Correct even though nametoken is never instantiated.",
     ("VC", "defattrvalid", False)),
    ("v01", "valid", 567, "04fcc32af58df40f0615b50f03dceb9203d540e150c01f2746cfb508959a74de",
     "Declarations cover #IMPLIED (one), #REQUIRED (two), #FIXED \"JavaBeans\" (three), and plain single-quoted 'defualt' (four, original spelling). Only one and three occur, with explicit Introduction and JavaBeans respectively. two/four are absent elements, not missing attributes on existing elements; no required-value use or default insertion is witnessed.",
     None),
    ("v02", "valid", 477, "c8f0eaa33995ef9e52d21e71189f11541f39b9689493bdc590488a517b5357e5",
     "Both #REQUIRED declarations are legal. Actual one chapter=\"Introduction\" and two chapter=\"JavaApplets\" supply the required attributes.",
     ("VC", "RequiredAttr", True)),
    ("v03", "valid", 435, "4b96e5cc9ef82eece1fe5728b3eb7c05aaa86901588646ea231572c393804447",
     "#FIXED \"Introduction\" is legal; one explicitly supplies matching Introduction. This is explicit-value satisfaction, not default insertion.",
     ("VC", "FixedAttr", True)),
    ("v04", "valid", 421, "fc2336bc8651a9fabed3fc81a815bcb439f0453dba747bb6108178b63a348bab",
     "Defaults \"a\" for (a|b) and \"hello\" for NMTOKEN satisfy [60] and the default-value VC. Neither attr nor nametoken occurs: declaration-only, no inserted-default witness.",
     ("VC", "defattrvalid", True)),
)
for suffix, category, size, sha, rationale, additional in DEFAULTDECL_FIXTURES:
    stem = f'ibm60{suffix}'
    case_id = f'ibm-{category}-P60-{stem}.xml'
    attrs = {'URI': f'{category}/P60/{stem}.xml', 'TYPE': category,
             'ID': case_id, 'ENTITIES': 'none', 'SECTIONS': '3.3.2'}
    if category != 'not-wf':
        attrs['OUTPUT'] = f'{category}/P60/out/{stem}.xml'
    lexical = {
        'Kind': 'production', 'Key': '60',
        'Expectation': 'production-violated' if suffix in ('n01', 'n02', 'n03', 'n04', 'n05') else 'production-satisfied',
        'Rationale': rationale + ' Static original-byte relevance only, not an execution or whole-document verdict.'
    }
    if suffix == 'i02':
        # Preserve the original primary VC and all historical evidence.
        CURATED_NAMED[case_id].setdefault('AdditionalRules', []).append(lexical)
        continue
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Bytes': size, 'Sha256': sha,
        'Profile': 'XML10-ed5', **lexical,
        'AdditionalRules': [] if additional is None else [{
            'Kind': additional[0], 'Key': additional[1],
            'Expectation': ('production-' if additional[0] == 'production' else 'constraint-') +
                           ('satisfied' if additional[2] else 'violated'),
            'Rationale': rationale + (' Validation-only VC, not mandatory nonvalidating rejection.'
                                     if additional[0] == 'VC' else ' Not a parser diagnostic.')
        }]
    }


# Original IBM P67/P68: local reference syntax is separate from named constraints.
# Reviewed against pinned XML 1.0 Fifth Edition section 4.1, not catalog labels.
IBM_REFERENCE_FIXTURES = (('ibm-not-wf-P68-ibm68n01.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n01.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n01.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n01.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 149,
   'Sha256': 'd14e395a5c6904dc0cee2f04db2a3bc58046b43ddac344c60054025829e9967e',
   'Profile': 'XML10-ed5'},
  [('production', '68', False), ('production', '67', False)],
  'Content contains &; with no Name; [68] and therefore this [67] reference are malformed. Static '
  'original-byte relevance only; no parser, validation, diagnostic-order, retrieval, output-comparison or '
  'runtime credit. Nonvalidating processors need not read external subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n02.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n02.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n02.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n02.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 156,
   'Sha256': '056f209b655474ce7727705acd3199655a610b9cea0d1df98a65767ae3997bb5',
   'Profile': 'XML10-ed5'},
  [('production', '68', False), ('production', '67', False)],
  'Explicit att contains &aaa without the required semicolon; declaration of aaa does not repair [68] '
  'spelling. Static original-byte relevance only; no parser, validation, diagnostic-order, retrieval, '
  'output-comparison or runtime credit. Nonvalidating processors need not read external subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n03.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n03.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n03.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n03.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 163,
   'Sha256': '77737678e675d32d9c1a96801d679ae0a167fcad4454543dc2be15dd42e1e6a6',
   'Profile': 'XML10-ed5'},
  [('production', '68', False), ('production', '67', False)],
  'Content contains & aaa; with a space before Name; [68] permits no such space. Static original-byte '
  'relevance only; no parser, validation, diagnostic-order, retrieval, output-comparison or runtime credit. '
  'Nonvalidating processors need not read external subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n04.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n04.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n04.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n04.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 173,
   'Sha256': 'ee4199c5f500da9e7b9ea58c1f5118fad418bec73f3b40eb0ff175e49fc602bf',
   'Profile': 'XML10-ed5'},
  [('production', '68', True), ('production', '67', True), ('WFC', 'wf-entdeclared', False)],
  'Explicit att="&aAa;" has legal [68] spelling but aAa differs case-sensitively from declared aaa; internal '
  'subset only, no PE references. Static original-byte relevance only; no parser, validation, '
  'diagnostic-order, retrieval, output-comparison or runtime credit. Nonvalidating processors need not read '
  'external subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n05.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n05.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n05.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n05.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 126,
   'Sha256': 'c8745c3cce99c967601fbe2e1a84db74dbcc30b30681e972607bd90df74e60b5',
   'Profile': 'XML10-ed5'},
  [('production', '68', True), ('production', '67', True), ('WFC', 'wf-entdeclared', False)],
  'Content &aaa; has legal spelling but no aaa declaration; internal subset only, no PE references. Static '
  'original-byte relevance only; no parser, validation, diagnostic-order, retrieval, output-comparison or '
  'runtime credit. Nonvalidating processors need not read external subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n06.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n06.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n06.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n06.xml',
                         'ENTITIES': 'parameter',
                         'SECTIONS': '4.1'},
   'Bytes': 225,
   'Sha256': 'd2ac5813c548752877d059b7e822ee6e931547e3b55b688de7e1673e4954f5cc',
   'Profile': 'XML10-ed5',
   'RequiredCompanions': [{'Member': 'xmlconf/ibm/not-wf/P68/ibm68n06.dtd',
                           'Bytes': 65,
                           'Sha256': '707c4de5917faa191f9b050f93e958c0b990eed84c06fbf026c33df63ab06fd9'}]},
  [('production', '68', True), ('production', '67', True), ('WFC', 'wf-entdeclared', False)],
  'Explicit att="&aaa;" is spelled legally. standalone="yes" requires a declaration outside the external '
  'subset/PE; aaa exists only in the external DTD. This is WFC Entity Declared, not merely VC Entity '
  'Declared or standalone validity. The DTD text declaration is version 1.0, encoding UTF-8. Static '
  'original-byte relevance only; no parser, validation, diagnostic-order, retrieval, output-comparison or '
  'runtime credit. Nonvalidating processors need not read external subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n07.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n07.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n07.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n07.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 203,
   'Sha256': 'f94ef66da341326af15331a6d0ebd26cacbdfd40d340c0d5fcf34f3857b72025',
   'Profile': 'XML10-ed5'},
  [('production', '68', True), ('production', '67', True), ('WFC', 'wf-entdeclared', False)],
  'The default att1 CDATA "&aaa;" precedes <!ENTITY aaa "aString"> in the internal subset without PE '
  'references, violating WFC declaration-before-default despite legal reference spelling. <root/> omits '
  'att1; no explicit-value or runtime default-insertion witness. Static original-byte relevance only; no '
  'parser, validation, diagnostic-order, retrieval, output-comparison or runtime credit. Nonvalidating '
  'processors need not read external subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n08.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n08.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n08.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n08.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 275,
   'Sha256': '9fc58453047c52b25131b28a1bf140d2cc918b88564ee02e9a42ba19c0faf01b',
   'Profile': 'XML10-ed5'},
  [('production', '68', True), ('production', '67', True), ('WFC', 'textent', False)],
  'Content &aImage; is spelled legally and aImage is declared SYSTEM "image.jpg" NDATA JPGformat; naming '
  'this unparsed entity violates Parsed Entity. The notation is declared; image.jpg is not a parsed '
  'companion to retrieve. Static original-byte relevance only; no parser, validation, diagnostic-order, '
  'retrieval, output-comparison or runtime credit. Nonvalidating processors need not read external '
  'subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n09.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n09.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n09.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n09.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 194,
   'Sha256': 'd2e3ee665ef025e852e4010645fdad8d888cef3057c20dfa36838dce04963831',
   'Profile': 'XML10-ed5'},
  [('production', '68', True), ('production', '67', True), ('WFC', 'norecursion', False)],
  'All references are legally spelled. Content &aaa; reaches the two-entity cycle aaa -> bbb -> aaa; No '
  'Recursion is violated indirectly, not by a self-reference. Forward references inside EntityValue are not '
  'attribute-default ordering violations. Static original-byte relevance only; no parser, validation, '
  'diagnostic-order, retrieval, output-comparison or runtime credit. Nonvalidating processors need not read '
  'external subsets/PEs.'),
 ('ibm-not-wf-P68-ibm68n10.xml',
  {'Member': 'xmlconf/ibm/not-wf/P68/ibm68n10.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_not-wf.xml',
   'CatalogAttributes': {'URI': 'not-wf/P68/ibm68n10.xml',
                         'TYPE': 'not-wf',
                         'ID': 'ibm-not-wf-P68-ibm68n10.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1'},
   'Bytes': 274,
   'Sha256': '2f53a224cf98c4023835bf9b8ae0cb5cac7f9893be730285c1aa2506a8218de7',
   'Profile': 'XML10-ed5'},
  [('production', '68', True), ('production', '67', True), ('WFC', 'norecursion', False)],
  'All references are legally spelled. Content &aaa; reaches the five-entity cycle aaa -> bbb -> ccc -> ddd '
  '-> eee -> aaa; No Recursion is violated indirectly. Forward EntityValue references do not establish a '
  'declaration-before-default violation. Static original-byte relevance only; no parser, validation, '
  'diagnostic-order, retrieval, output-comparison or runtime credit. Nonvalidating processors need not read '
  'external subsets/PEs.'),
 ('ibm-invalid-P68-ibm68i01.xml',
  {'Member': 'xmlconf/ibm/invalid/P68/ibm68i01.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_invalid.xml',
   'CatalogAttributes': {'URI': 'invalid/P68/ibm68i01.xml',
                         'TYPE': 'error',
                         'ID': 'ibm-invalid-P68-ibm68i01.xml',
                         'ENTITIES': 'parameter',
                         'SECTIONS': '4.1',
                         'OUTPUT': 'invalid/P68/out/ibm68i01.xml'},
   'Bytes': 211,
   'Sha256': 'e725ccf8c87f6aba1fa69f31d12da62e0ac72f4b2d77057de1610c9f2410e7ce',
   'Profile': 'XML10-ed5',
   'RequiredCompanions': [{'Member': 'xmlconf/ibm/invalid/P68/ibm68i01.dtd',
                           'Bytes': 141,
                           'Sha256': 'bfb9c117814a3fa7155af8b8b8fe4bf5409184613c094a292a8c415ed547900c'}]},
  [('production', '68', True), ('production', '67', True), ('VC', 'vc-entdeclared', False)],
  'External subset declares ge1 but default attr1 references undeclared ge2. Entity Declared is a VC for '
  'this non-standalone external-subset document, not WFC. Instance a explicitly supplies attr1="xyz"; the '
  'defective default is not used but its declaration still violates the VC. Catalog-selected historical '
  "OUTPUT: 65 bytes, SHA-256 0259a806665026c50fa2dbdc8169f3c01cef0d238866f73af33f0aedf1df1539; '<root>&#10;  "
  'pcdata content&#10;  <a attr1="xyz"></a>&#10;</root>\'. Static original-byte relevance only; no parser, '
  'validation, diagnostic-order, retrieval, output-comparison or runtime credit. Nonvalidating processors '
  'need not read external subsets/PEs.'),
 ('ibm-invalid-P68-ibm68i02.xml',
  {'Member': 'xmlconf/ibm/invalid/P68/ibm68i02.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_invalid.xml',
   'CatalogAttributes': {'URI': 'invalid/P68/ibm68i02.xml',
                         'TYPE': 'error',
                         'ID': 'ibm-invalid-P68-ibm68i02.xml',
                         'ENTITIES': 'parameter',
                         'SECTIONS': '4.1',
                         'OUTPUT': 'invalid/P68/out/ibm68i02.xml'},
   'Bytes': 211,
   'Sha256': '6d17f0fa32ce93c54080a76a27a895364bfcae016bf71d65a58c3116841c29c9',
   'Profile': 'XML10-ed5',
   'RequiredCompanions': [{'Member': 'xmlconf/ibm/invalid/P68/ibm68i02.dtd',
                           'Bytes': 136,
                           'Sha256': 'c06487aa9905ead86c6a027f85388e41c2f46058e420b1c926abab8d8d3546a0'}]},
  [('production', '68', True), ('production', '67', True), ('VC', 'vc-entdeclared', False)],
  'External subset default attr1 references ge1 before its later declaration. VC Entity Declared requires '
  'declaration BEFORE the attribute-list declaration, not just eventual existence. Instance a explicitly '
  'supplies attr1="xyz"; no default insertion is witnessed. Catalog-selected historical OUTPUT: 65 bytes, '
  "SHA-256 0259a806665026c50fa2dbdc8169f3c01cef0d238866f73af33f0aedf1df1539; '<root>&#10;  pcdata "
  'content&#10;  <a attr1="xyz"></a>&#10;</root>\'. Static original-byte relevance only; no parser, '
  'validation, diagnostic-order, retrieval, output-comparison or runtime credit. Nonvalidating processors '
  'need not read external subsets/PEs.'),
 ('ibm-invalid-P68-ibm68i03.xml',
  {'Member': 'xmlconf/ibm/invalid/P68/ibm68i03.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_invalid.xml',
   'CatalogAttributes': {'URI': 'invalid/P68/ibm68i03.xml',
                         'TYPE': 'error',
                         'ID': 'ibm-invalid-P68-ibm68i03.xml',
                         'ENTITIES': 'both',
                         'SECTIONS': '4.1',
                         'OUTPUT': 'invalid/P68/out/ibm68i03.xml'},
   'Bytes': 231,
   'Sha256': '64c9ff888b89d9165d41af14e1e7821a4f69a9f0ec24357d6402a0f960dbe208',
   'Profile': 'XML10-ed5',
   'RequiredCompanions': [{'Member': 'xmlconf/ibm/invalid/P68/ibm68i03.ent',
                           'Bytes': 138,
                           'Sha256': '9927d971ab0bcddbe7e631d759c073c9c716ed0a01d66e3ac67dc1e32db8c6fa'}]},
  [('production', '68', True), ('production', '67', True), ('VC', 'vc-entdeclared', False)],
  "standalone='no'; external PE pe1 is declared before %pe1;. Its text declares ge1 but default attr1 "
  'references undeclared ge2. VC Entity Declared applies, not WFC. No a element occurs: this is an unused '
  'default declaration, still constrained by the VC. Catalog-selected historical OUTPUT: 39 bytes, SHA-256 '
  "b571b1b4631f7413c041b27bd3904d740f5c29f0e4462115a0eacd7723dca445; '<root>&#10;  pcdata "
  "content&#10;</root>'. Static original-byte relevance only; no parser, validation, diagnostic-order, "
  'retrieval, output-comparison or runtime credit. Nonvalidating processors need not read external '
  'subsets/PEs.'),
 ('ibm-invalid-P68-ibm68i04.xml',
  {'Member': 'xmlconf/ibm/invalid/P68/ibm68i04.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_invalid.xml',
   'CatalogAttributes': {'URI': 'invalid/P68/ibm68i04.xml',
                         'TYPE': 'error',
                         'ID': 'ibm-invalid-P68-ibm68i04.xml',
                         'ENTITIES': 'both',
                         'SECTIONS': '4.1',
                         'OUTPUT': 'invalid/P68/out/ibm68i04.xml'},
   'Bytes': 231,
   'Sha256': '3d94f2a60f82c502cadfc63b2f5a7dbcfe30a477eb60fb4e0feb8fe3cb95f9a9',
   'Profile': 'XML10-ed5',
   'RequiredCompanions': [{'Member': 'xmlconf/ibm/invalid/P68/ibm68i04.ent',
                           'Bytes': 138,
                           'Sha256': 'ac0a46dab04a99c38d7e1e6f60e3ee451d196631e711778ef6aae8c49877e399'}]},
  [('production', '68', True), ('production', '67', True), ('VC', 'vc-entdeclared', False)],
  "standalone='no'; external PE pe1 is declared before %pe1;. Its default attr1 references ge1 before its "
  'later declaration, violating VC declaration-before-default even though ge1 eventually exists. No a '
  'element occurs; unused defaults remain constrained. Catalog-selected historical OUTPUT: 39 bytes, SHA-256 '
  "b571b1b4631f7413c041b27bd3904d740f5c29f0e4462115a0eacd7723dca445; '<root>&#10;  pcdata "
  "content&#10;</root>'. Static original-byte relevance only; no parser, validation, diagnostic-order, "
  'retrieval, output-comparison or runtime credit. Nonvalidating processors need not read external '
  'subsets/PEs.'),
 ('ibm-valid-P67-ibm67v01.xml',
  {'Member': 'xmlconf/ibm/valid/P67/ibm67v01.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_valid.xml',
   'CatalogAttributes': {'URI': 'valid/P67/ibm67v01.xml',
                         'TYPE': 'valid',
                         'ID': 'ibm-valid-P67-ibm67v01.xml',
                         'ENTITIES': 'none',
                         'SECTIONS': '4.1',
                         'OUTPUT': 'valid/P67/out/ibm67v01.xml'},
   'Bytes': 218,
   'Sha256': '52d9f9a568b102b5e0ad7d6ab8782f5f0e1d1fbefb4faf66b6778a772544bc93',
   'Profile': 'XML10-ed5'},
  [('production', '67', True), ('production', '68', True), ('production', '66', True)],
  'Explicit attr contains &ge1;&#65; and content contains &ge1; &#66;. [67] selects [68] EntityRef for &ge1; '
  'and [66] CharRef for decimal &#65; and &#66;, yielding xyzA and xyz B respectively; neither character '
  'reference is [68]. Catalog-selected historical OUTPUT: 40 bytes, SHA-256 '
  '64f220e4af9c93ad3640e4c5cbf42ab406d2d99910198283a874962f0e18249f; \'<root attr="xyzA">&#10;xyz '
  "B&#10;</root>'. Static original-byte relevance only; no parser, validation, diagnostic-order, retrieval, "
  'output-comparison or runtime credit. Nonvalidating processors need not read external subsets/PEs.'),
 ('ibm-valid-P68-ibm68v01.xml',
  {'Member': 'xmlconf/ibm/valid/P68/ibm68v01.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_valid.xml',
   'CatalogAttributes': {'URI': 'valid/P68/ibm68v01.xml',
                         'TYPE': 'valid',
                         'ID': 'ibm-valid-P68-ibm68v01.xml',
                         'ENTITIES': 'parameter',
                         'SECTIONS': '4.1',
                         'OUTPUT': 'valid/P68/out/ibm68v01.xml'},
   'Bytes': 207,
   'Sha256': '08ff2f4d0808d52ab4decbbc856da1301c4fb33b04cc0b51c5fc43a3ef63fe09',
   'Profile': 'XML10-ed5',
   'RequiredCompanions': [{'Member': 'xmlconf/ibm/valid/P68/ibm68v01.dtd',
                           'Bytes': 80,
                           'Sha256': 'fce92f4cf8dffdbdd575f17aef06c0a543d00e5f57bf3be43dfae32fc818d329'}]},
  [('production', '68', True), ('production', '67', True), ('VC', 'vc-entdeclared', True)],
  'External subset declares ge1 before default attr1="&ge1;", satisfying VC Entity Declared. Instance a '
  'explicitly supplies attr1="xyz", overriding the abcdef default; no inserted-default witness. '
  'Catalog-selected historical OUTPUT: 65 bytes, SHA-256 '
  "0259a806665026c50fa2dbdc8169f3c01cef0d238866f73af33f0aedf1df1539; '<root>&#10;  pcdata content&#10;  <a "
  'attr1="xyz"></a>&#10;</root>\'. Static original-byte relevance only; no parser, validation, '
  'diagnostic-order, retrieval, output-comparison or runtime credit. Nonvalidating processors need not read '
  'external subsets/PEs.'),
 ('ibm-valid-P68-ibm68v02.xml',
  {'Member': 'xmlconf/ibm/valid/P68/ibm68v02.xml',
   'Catalog': 'xmlconf/ibm/ibm_oasis_valid.xml',
   'CatalogAttributes': {'URI': 'valid/P68/ibm68v02.xml',
                         'TYPE': 'valid',
                         'ID': 'ibm-valid-P68-ibm68v02.xml',
                         'ENTITIES': 'both',
                         'SECTIONS': '4.1',
                         'OUTPUT': 'valid/P68/out/ibm68v02.xml'},
   'Bytes': 229,
   'Sha256': '3b9b5693c05a2d79a43ff339ff8e74cb041f0ef088caca8c4f3638a3376b4658',
   'Profile': 'XML10-ed5',
   'RequiredCompanions': [{'Member': 'xmlconf/ibm/valid/P68/ibm68v02.ent',
                           'Bytes': 78,
                           'Sha256': 'a1a08a0982f2d50800650367ec088b6987fad7359160a0668cb38853f65c153a'}]},
  [('production', '68', True), ('production', '67', True), ('VC', 'vc-entdeclared', True)],
  'standalone=\'no\'; pe1 is declared before %pe1;. External PE declares ge1 before default attr1="&ge1;", '
  'satisfying VC Entity Declared. No a element occurs, so the default is unused. Catalog-selected historical '
  "OUTPUT: 39 bytes, SHA-256 b571b1b4631f7413c041b27bd3904d740f5c29f0e4462115a0eacd7723dca445; '<root>&#10;  "
  "pcdata content&#10;</root>'. Static original-byte relevance only; no parser, validation, "
  'diagnostic-order, retrieval, output-comparison or runtime credit. Nonvalidating processors need not read '
  'external subsets/PEs.'))

for case_id, identity, links, rationale in IBM_REFERENCE_FIXTURES:
    rules = [{
        'Kind': kind, 'Key': key,
        'Expectation': ('production-' if kind == 'production' else 'constraint-') +
                       ('satisfied' if satisfied else 'violated'),
        'Rationale': rationale
    } for kind, key, satisfied in links]
    if case_id in CURATED_NAMED:
        # Preserve the historical primary, identity and rationale; never shadow it.
        pin = CURATED_NAMED[case_id]
        pin.setdefault('AdditionalRules', []).extend(
            rule for rule in rules
            if (rule['Kind'], rule['Key']) != (pin['Kind'], pin['Key']))
    else:
        CURATED_PRODUCTIONS[case_id] = {
            **identity, **rules[0], 'AdditionalRules': rules[1:]
        }


# Original IBM P66: CharRef spelling and Legal Character are separate claims.
for suffix, sha, rationale in (
    ('n01', '4acc532f3474b32c919f52e77dad41366195acd9f72caf78fb38c7a1ac38e8a6',
     'Unused entity aaa has &#002f; in its EntityValue: f is not a decimal digit and the hexadecimal #x introducer is absent. Non-use does not repair the malformed Reference in [9].'),
    ('n02', '93612bb3b486dc793bdf396345c86d5ecceda0777673240309d322b43c7a686a',
     'Instance AttValue contains &#x003a without its required semicolon before the closing quote; the hexadecimal digits themselves are legal.'),
    ('n03', '85adfa587ef7ba543272e0417c0d65fa0359b20528d8d49f077f47e0491bcdea',
     'Unused entity aaa has &49; in its EntityValue. It is neither [66] CharRef (no #) nor [68] EntityRef (4 fails NameStartChar). Thus [67] Reference has no matching alternative; this is not an undeclared legal entity Name. Non-use does not repair [9] syntax.'),
    ('n04', '67e7698767430390ad0505ceff107d2db66020f27dc18eb8a703734bbd6e1ca2',
     'Instance AttValue has &#5~0;: ~ is not in decimal [0-9]+.'),
    ('n05', 'db6f33741755b15ee5a8b84eaa8cd6fc4a6afc33be1d8097bbd9de1ca1631f02',
     'Unused entity aaa has &#x002g; in its EntityValue: g is outside hexadecimal [0-9a-fA-F]+. Non-use does not repair the malformed Reference in [9].'),
    ('n06', '23ba9d733be0be93a01b462b5c82ac4b8857998664fea2eb8f6b3b9ec778e0cc',
     'Instance AttValue has &#x006G;: uppercase G is outside hexadecimal [0-9a-fA-F]+.'),
    ('n07', '27f8c196f42f38e234e61e1c88ca07a34e91cabc72d9a80f28d121449673cfd7',
     'Unused entity aaa has &#x0=2f; in its EntityValue: = interrupts the hexadecimal digits. Non-use does not repair the malformed Reference in [9].'),
    ('n08', 'e8706fdffa5ef6979a9391a1f2e65b5924c3e8bdcef4fa156a8ac64f2ab1a48f',
     'Instance AttValue has &#56.0;: . is not a decimal digit; numeric references do not accept fractional notation.'),
    ('n09', '8d74d7b43a7817f365835cd4e36e6d1b172227cd777ae550ffb7545e6ae873b1',
     'Unused entity aaa has &#x00/2f; in its EntityValue: / interrupts the hexadecimal digits. Non-use does not repair the malformed Reference in [9].'),
    ('n10', '6ad040528f2ad19a83de566be970e3b7c65a48df94538aa00f00a3aa3085dc49',
     'Instance AttValue has &#51);: ) occurs between the decimal digits and the required semicolon and is not a digit.'),
    ('n11', '951cb35e8404ea90be0f7ffa44c46de242a61a4dddbd1c023bfcea1bbdbe9844',
     'Unused entity aaa has &#x00 2f; in its EntityValue: literal space interrupts the hexadecimal digits. Non-use does not repair the malformed Reference in [9].'),
    ('n12', '4ee01ba7cc34cf94c41c743e7d0341db36e27e4895985db0f69a170352991c63',
     'Instance AttValue has &#x0000;: legal [66] spelling including leading zeros, but the referred U+0000 is excluded by [2] Char.'),
    ('n13', 'd8c7235f25c4797824b7635f5fc4e500a54fb5de899439ef5c6d6ff53a9a3428',
     'Instance AttValue has &#x001f;: legal [66] spelling including leading zeros, but U+001F is excluded by [2] Char, unlike permitted U+0009/U+000A/U+000D.'),
    ('n14', 'f3dea670d1af29a173acb290f57326cee2c8368bdf5eef7f1a552fa7707a0a4b',
     'Instance AttValue has &#xfffe;: legal [66] hexadecimal spelling, but U+FFFE is outside the [2] Char BMP range ending at U+FFFD.'),
    ('n15', '05225720034bfc1f37fbe0d4720be549291011e08e1f93b980e6db161553eb5f',
     'Instance AttValue has &#xffff;: legal [66] hexadecimal spelling, but U+FFFF is outside the [2] Char BMP range ending at U+FFFD.'),
    ('v01', '4f19a350e46f0faa31fe52a2fa1f63bf240fa015352e98306a39d1c7f085dd99',
     'Root content contains exactly &#9;&#09;&#0000000009; then &#xA;&#xa;&#x0A;&#x00000000A; then &#x0d; on its own line. Other spellings include &#xAB; &#xab; &#xCD; &#xcD; &#xEf; &#xef;, &#67; &#x43; &#x5f;, &#x20; &#xD7A3; &#xAC00;, &#xF900; &#xFFFD;, and &#x10000; &#x10FFFF;. All have legal [66] spelling, including leading zeros and both hex letter cases, and refer to [2] Char values. U+10FFFF is legal: the supplementary range includes its upper endpoint despite its noncharacter designation.'),
):
    category = 'valid' if suffix == 'v01' else 'not-wf'
    stem = f'ibm66{suffix}'
    case_id = f'ibm-{category}-P66-{stem}.xml'
    attrs = {'URI': f'{category}/P66/{stem}.xml', 'TYPE': category,
             'ID': case_id, 'ENTITIES': 'none', 'SECTIONS': '4.1'}
    if category == 'valid':
        attrs['OUTPUT'] = f'valid/P66/out/{stem}.xml'
    legal_spelling = suffix in ('n12', 'n13', 'n14', 'n15', 'v01')
    pin = {
        'Member': 'xmlconf/ibm/' + attrs['URI'],
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': '66',
        'Expectation': 'production-satisfied' if legal_spelling else 'production-violated',
        'Rationale': rationale + ' Static original-byte relevance only; no parser, diagnostic-order, validation, output-comparison or execution verdict.'
    }
    if legal_spelling:
        pin['AdditionalRules'] = [{
            'Kind': 'WFC', 'Key': 'wf-Legalchar',
            'Expectation': 'constraint-satisfied' if category == 'valid' else 'constraint-violated',
            'Rationale': rationale + ' WFC Legal Character concerns the referred value, independently of lexical [66]; no execution or output oracle is inferred.'
        }]
    elif suffix == 'n03':
        pin['AdditionalRules'] = [{
            'Kind': 'production', 'Key': key, 'Expectation': 'production-violated',
            'Rationale': rationale + ' Static syntax only, not an Entity Declared constraint or execution verdict.'
        } for key in ('67', '68')]
    CURATED_PRODUCTIONS[case_id] = pin


# Original IBM P69: spelling, declaration order and placement are independent.
for suffix, sha, rationale in (
    ('n01', '86eb9225fbb187bc062c6c5dbad79d65a716e0616124426a67285cd9900a52de',
     '%; lacks the required Name.'),
    ('n02', 'a4ef5413783c8f1ff0c3ecd93413bde3fce3175990a690515ed260698ad8123c',
     '%paaa lacks the required semicolon.'),
    ('n03', '1fd933310aea9e1949bed4c048dc782e1ae80cbf148531d978d4c4a0382909d8',
     '%paaa ; has forbidden S between Name and semicolon.'),
    ('n04', 'de00aa58704fe9906ee80a8c1668229c85ad6c798ff9b2289a09c6ea214faa8f',
     '% paaa; has forbidden S between % and Name.'),
    ('n05', '784908e8a143541fa6271f3b6475b129d6669a05281c2c37009f1d9118246d0a',
     'standalone="yes"; well-spelled %paaa; precedes its internal declaration, between declarations. '
     'The REC vc-entdeclared PE-order sentence requires the declaration to precede any reference. '
     'Its preceding conditional name-match clause excludes standalone documents, but the PE-order sentence is unqualified. '
     'wf-entdeclared applies under standalone=yes, yet its name-match requirement has a matching internal declaration; '
     'its explicit precedence sentence concerns GENERAL entities in attribute defaults, not this PE. '
     'Thus the comment calling this WFC Entity Declared is not an exact rule attribution. Raw TYPE=error is preserved.'),
    ('n06', '5a59625d177c807634998e261c66672e415e9d4545f44daacc23c94e4732dd60',
     'Well-spelled %paaa; occurs inside the internal GE bbb EntityValue, violating PEs in Internal Subset. '
     'paaa contains &bbb;, but no top-level PE expansion or instance entity use occurs. '
     'The recursive-reference comment is not an executed No Recursion witness.'),
    ('n07', 'a60c1e75d7e839c718ade59b78ea39693d88de85f996e722981c73e4f4fdcf5c',
     'Well-spelled %paaa; occurs inside the internal GE eee EntityValue, violating PEs in Internal Subset. '
     'paaa contains &bbb;, and bbb -> ccc -> ddd -> eee are general-entity references; '
     'no top-level PE expansion or instance entity use occurs. The indirect-recursion comment is not an executed No Recursion witness.'),
    ('i01', '54e963d7c9de94eef2d86fbf3761ebdf3b064fabdf75a3aea5117c4a6ca5f942',
     'External subset declares pe1 but references undeclared %pe2; between declarations. '
     'No standalone declaration: VC Entity Declared name matching is violated.'),
    ('i02', 'e5a542d5f7e59692902798d7dd9d6af24097b9621d8042b16b52943e79e12e35',
     'External subset references %pe1; BEFORE its declaration, literally between declarations, NOT inside an attribute default despite the comment. '
     'The earlier default references general ge1, already declared. No standalone declaration: VC Entity Declared PE order is violated.'),
    ('i03', '7e76c9776f0c2eb11ccdaf7c0ba94004549900eab9e270e823f58032eaf6a3c4',
     'standalone=no; internal pe1 is declared before %pe1;. Its external .ent declares pe2 but references undeclared %pe3; '
     'between declarations, violating VC Entity Declared name matching. No a element occurs.'),
    ('i04', '0d5bbe6ede135f73e7cc7963e9840c52cc9dd5016b46082a379bcb682fa3c460',
     'standalone=no; internal pe1 is declared before %pe1;. Its external .ent references %pe2; BEFORE its declaration, '
     'literally between declarations, NOT in an attribute default despite the comment. The earlier default references already-declared ge1. '
     'VC Entity Declared PE order is violated; no a element occurs.'),
    ('v01', '57ba033cb8f7ca80141e78f581a9264a691d73c008863c8493ba76f630b15005',
     'standalone=no; internal pe1 is declared before both internal and external-subset %pe1; references; its replacement is a comment. '
     'VC Entity Declared is satisfied. External ge1 precedes its attribute default reference; the instance explicitly supplies attr1="xyz".'),
    ('v02', '8a97c4475aaed2e05de4c0e24866f2a43e060fc89744c60fdafb1b55e088a11f',
     'standalone=no; internal external-PE declaration pe1 precedes %pe1;. Its .ent declares epe1 before %epe1;, which supplies a comment. '
     'VC Entity Declared is satisfied. External ge1 precedes its default reference, but no a element occurs.'),
):
    category = {'n': 'not-wf', 'i': 'invalid', 'v': 'valid'}[suffix[0]]
    stem = 'ibm69' + suffix
    case_id = f'ibm-{category}-P69-{stem}.xml'
    uri = f'{category}/P69/{stem}.xml'
    attrs = {'URI': uri, 'TYPE': 'error' if suffix == 'n05' or category == 'invalid' else category,
             'ID': case_id, 'ENTITIES': 'none' if category == 'not-wf' else
             'parameter' if suffix in ('i01', 'i02', 'v01') else 'both', 'SECTIONS': '4.1'}
    if category != 'not-wf':
        attrs['OUTPUT'] = f'{category}/P69/out/{stem}.xml'
        size, output_sha = ((65, '0259a806665026c50fa2dbdc8169f3c01cef0d238866f73af33f0aedf1df1539')
                            if suffix in ('i01', 'i02', 'v01') else
                            (39, 'b571b1b4631f7413c041b27bd3904d740f5c29f0e4462115a0eacd7723dca445'))
        rationale += f' Catalog-selected historical OUTPUT identity only: {size} bytes, SHA-256 {output_sha}.'
    rationale += (' Static original-byte relevance only; no parser, validation, diagnostic-order, retrieval, '
                  'output-comparison or runtime verdict. Nonvalidating processors need not read external subsets/PEs.')
    pin = {'Member': 'xmlconf/ibm/' + uri,
           'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml', 'CatalogAttributes': attrs,
           'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': '69',
           'Expectation': 'production-violated' if suffix in ('n01', 'n02', 'n03', 'n04') else 'production-satisfied',
           'Rationale': rationale}
    if suffix in ('n06', 'n07'):
        pin['AdditionalRules'] = [{'Kind': 'WFC', 'Key': 'wfc-PEinInternalSubset',
                                   'Expectation': 'constraint-violated', 'Rationale': rationale}]
    elif suffix == 'n05' or category != 'not-wf':
        pin['AdditionalRules'] = [{'Kind': 'VC', 'Key': 'vc-entdeclared',
                                   'Expectation': 'constraint-satisfied' if category == 'valid' else 'constraint-violated',
                                   'Rationale': rationale}]
    companion = {
        'i01': ('dtd', 201, '74326b4d3e15e008652c1290422967c0714c7855727670ce6563527f0d179ad8'),
        'i02': ('dtd', 198, '58f8e7b40c7aa0996c751885c5bb98440884a9d63273bfd60fac969dee05309b'),
        'i03': ('ent', 201, '61e2342f86772494303b8964ae6912b7eb2472302e8fc9bc110392cc99c9d45b'),
        'i04': ('ent', 202, 'da1611b8b34867cef88015f12aa54e221161095b6d17e11a26982e215b7ce120'),
        'v01': ('dtd', 85, '8ccff0ab8f8622bb888410a423e20e8d2468af6796cbf88b6364adec32c0faa9'),
        'v02': ('ent', 131, '0b9197a6b6be5f2ae7a982eaa8a8e337af47cc60e2ce708cde8fe7dcba1a1de3'),
    }.get(suffix)
    if companion:
        extension, size, companion_sha = companion
        pin['RequiredCompanions'] = [{'Member': 'xmlconf/ibm/' + uri[:-3] + extension,
                                      'Bytes': size, 'Sha256': companion_sha}]
    CURATED_PRODUCTIONS[case_id] = pin


# IBM P73–P76: exact originals; no P73 n02 exists in the pinned catalog.
for production, suffix, sha, rationale in (
    ('73', 'n01', 'bc3b7fb597e379e713fdfe6c7fe647e90242400b48e17380c9bc23ad4b00ff58',
     "NDATA JPGformat precedes SYSTEM: [73] requires ExternalID before optional NDataDecl; the later SYSTEM cannot repair the order."),
    ('73', 'n03', '91a3bb8db062c45b86a598fb6b6988c0a04c885c64520ace3bd58aa85ef90190',
     "NDATA JPGformat has no preceding ExternalID, so neither alternative of [73] matches."),
    ('74', 'n01', 'f4ea32bafe6a1709b2b1b3041923f716a9e33f649ada30949ac02cfe7686a8f1',
     "SYSTEM \"image.jpg\" is a complete legal ExternalID and satisfies [74] PEDef. NDATA JPGformat is trailing material forbidden by [72], not a malformed PEDef or a permitted unparsed parameter entity."),
    ('75', 'n01', '22faf502ac23a16b311d84a88a9e1537be1da7a5ad7dcafd6f3919fe5f3bb075',
     "Lowercase system is not the SYSTEM keyword of [75]."),
    ('75', 'n02', '9bacc2aea7c6d68ea25a204a54b0620f6876887af7205e873ab07f855db8159f',
     "Lowercase public is not the PUBLIC keyword of [75]."),
    ('75', 'n03', '0925ae1152a253c39c7ef429a738a6f25ff90436faa60f0e37c74f7704ced011',
     "Mixed-case Public is not the PUBLIC keyword of [75]."),
    ('75', 'n04', '185cef7f3b71e3de5e129005493bb8e6b75ec05a5aeb16193bac4eb5bf7d289e',
     "The two quoted literals precede PUBLIC; [75] requires the keyword first."),
    ('75', 'n05', '44eefc408257f1175b1d98bd953fee62cfd199b09d790a8223e87f7bf66654f5',
     "SYSTEM\"image.jpg\" lacks required S after SYSTEM."),
    ('75', 'n06', '0d6dccfac50d1a249edce1076b5697c884079b3266388aab520a445b4c8852c4',
     "SYSTEM is followed by S then >, with no SystemLiteral."),
    ('75', 'n07', 'b71fdcc59bc61472e0fbd974f1554f638d775ff2625668041f990745bb42a34b',
     "PUBLIC \"-//W3C//DTD//EN\"\"empty.dtd\" lacks S between the two literals."),
    ('75', 'n08', 'ef1810ec7c15cc2cf80b7875c7d739e55b093742f8216e7e029e848200a76dbd',
     "The quoted public and system identifiers have no preceding PUBLIC keyword."),
    ('75', 'n09', 'd12dd0d49039e40bf2ea38a4c44ac50d3d7da39b86f0b32b71ee9570c97fb862',
     "PUBLIC\"-//W3C//DTD//EN\" lacks S after PUBLIC."),
    ('75', 'n10', 'ddc8070c3e6f79733526da43fbd8da5c3d1047ab1546813e89168acfd1111ff5',
     "The sole quoted literal \".\\empty.dtd\" contains backslash (0x5C), which is not PubidChar [13], so it is not a PubidLiteral [12]. Independently, PUBLIC has no second, system literal. The comment claiming merely a missing PubidLiteral is incomplete."),
    ('75', 'n11', '74b42ff6f022e86f22eb3c4c6d3f742ef829cdfc7456a09b2fc414a004024538',
     "Lowercase public is not PUBLIC; independently the second, system literal is omitted."),
    ('75', 'n12', '0b5db8e58302922bb9d28dbba802a0a1a08f9df553fb3d4ce9d01f4a8ceb0f86',
     "The quoted \"image.jpg\" is a legal internal EntityValue and satisfies [73]; trailing SYSTEM violates the [71] declaration envelope. In the intended external form [75] requires SYSTEM before its system literal, not after. This is not an illegal EntityValue."),
    ('75', 'n13', 'acba79979d320b895d5d1642e1da168548a57a41bb66ed7590cd4e0822a52a18',
     "The first quoted literal precedes PUBLIC; [75] requires PUBLIC first."),
    ('76', 'n01', '3bd362015f4f7229aaf78158baf5b0e823c7a679a8cb7dbf12f948c132697806',
     "Lowercase ndata is not the NDATA keyword of [76]."),
    ('76', 'n02', '66fbddf396a3ae7b9f54a4107ff922facf7991842080431c4c9561991425564f',
     "Mixed-case NData is not the NDATA keyword of [76]."),
    ('76', 'n03', 'e967b24cb6273bdfcc46d11992ebeb5e08978ba5f1800267687d39843ecf8585',
     "The bytes \"image.jpg\"NDATA lack the initial S required by [76]."),
    ('76', 'n04', 'd4a2047f74c6871835fb2eafee3c82e819f190977b67893fa77db3a72adaf4da',
     "JPGformat follows the system literal without the NDATA keyword required by [76]."),
    ('76', 'n05', 'd7b5a41c32b67782c2f719893f7b87195312620016047055914f3ac07950b544',
     "NDATA is followed immediately by >: both required S and notation Name are missing."),
    ('76', 'n06', 'e13ef49b4de72e339ed34429065989a0d585366dbec3cd160401206704cd2a1b',
     "NDATAJPGformat lacks S between NDATA and notation Name."),
    ('76', 'n07', '01f5559dd18afd699bc381668042610eed0991c8b239c928c65c09ddf2301484',
     "JPGformat NDATA reverses the required keyword and Name order."),
    ('76', 'i01', '86a5180294287c777e61b119011bc115f5d1268b3ec8fab2260af89b904cc23f',
     "NDATA JPGformat satisfies [76] syntax, but JPGformat has no notation declaration: VC Notation Declared is violated independently of syntax. The internal PE supplies an att2 declaration whose default references ge1 (\"attdefaultvalue\"); the instance explicitly has att2=\"any\", and historical OUTPUT is <root att2=\"any\"></root>, not the default. No entity or notation resource is retrieved."),
):
    category = 'invalid' if suffix == 'i01' else 'not-wf'
    stem = f'ibm{production}{suffix}'
    uri = f'{category}/P{production}/{stem}.xml'
    case_id = f'ibm-{category}-P{production}-{stem}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id, 'ENTITIES': 'none',
             'SECTIONS': '4.2' if production in ('73', '74') else '4.2.2'}
    if category == 'invalid':
        attrs['OUTPUT'] = f'{category}/P{production}/out/{stem}.xml'
    satisfied = production == '74' or category == 'invalid'
    pin = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-satisfied' if satisfied else 'production-violated',
        'Rationale': rationale + ' Static original-byte relevance only; no parser, validation, diagnostic-order, retrieval or output-comparison verdict. The orphan P75 empty.dtd is not a referenced companion; image and notation identifiers authorize no guessed companions or fetches.'
    }
    links = []
    if production == '73':
        links = [('71', False)]
    elif production == '74':
        links = [('75', True), ('72', False)]
    elif production == '75' and suffix in ('n01', 'n05', 'n06'):
        links = [('73', False), ('71', False)]
    elif production == '75' and suffix == 'n12':
        links = [('73', True), ('71', False)]
    elif production == '76':
        # Even without a matching optional NDataDecl, SYSTEM "image.jpg" alone matches EntityDef.
        links = [('75', True), ('73', True), ('71', category == 'invalid')]
        rationale += (' The complete ExternalID satisfies the ExternalID-only prefix of [73]; the malformed '
                      'trailing text prevents the enclosing [71] from closing.' if category == 'not-wf' else
                      ' The complete ExternalID plus NDataDecl satisfies [73] in the enclosing [71].')
    pin['AdditionalRules'] = [
        {'Kind': 'production', 'Key': key,
         'Expectation': 'production-satisfied' if ok else 'production-violated',
         'Rationale': rationale + ' Byte-specific subproduction/envelope link only; no execution verdict.'}
        for key, ok in links
    ]
    if category == 'invalid':
        pin['AdditionalRules'].append({
            'Kind': 'VC', 'Key': 'not-declared', 'Expectation': 'constraint-violated',
            'Rationale': 'The unparsed ge2 names undeclared JPGformat. [76] syntax is satisfied, but Notation Declared is violated even though ge2 is unused; no validating execution is claimed.'
        })
    CURATED_PRODUCTIONS[case_id] = pin


# IBM XML 1.0 P77–P81 originals (not ibm/xml-1.1). REC has no [79].
# Catalog bytes are authenticated by the pinned archive; these are their SHA-256s:
# not-wf: 86e535b523bced01e7de61d3e3c5596123173a97e94313a5a79453c0bbb2ab0e
# valid: 821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f
for stem, sha, companions in (
    ("ibm77n01", "80c5952efbcb09f883cea67a53865ad00ee9ca86fe3716b9b260812715443b00", [["xmlconf/ibm/not-wf/P77/ibm77n01.ent",98,"1245ffbda1b0f45308c1b21acf1f0c00296d2ab3e94897add3f0ce7ae6f02ad5"]]),
    ("ibm77n02", "ff8a134012983a9ea1b1717fec546ce60b0bd7bbccb76a92a75e6ce0618ee37b", [["xmlconf/ibm/not-wf/P77/ibm77n02.ent",82,"ab2e149f099d05df62fca54b19d8508784716de66d5018392ec0b78d5dc4193e"]]),
    ("ibm77n03", "00e6f428841e41266f2a0973df5493198fb013ddb980b8e626617d9dd10cac46", [["xmlconf/ibm/not-wf/P77/ibm77n03.ent",78,"5619bd3409c321a0c78277185e1e4cf07db7bb94252179abbc8f46caba6cfd98"]]),
    ("ibm77n04", "ad56f8983d000037c568d3245a49c6586d982c19a6577540aab2913af714f1f8", [["xmlconf/ibm/not-wf/P77/ibm77n04.ent",81,"38f43c07812a5f031ad82ce980be0dc7734de8528ac234a8eda87284b12dfef6"]]),
    ("ibm78n01", "7366e6a964d0784ed698a4bdb28bd363ed33d4e6ee1b3b1ac22d6b1b087ded06", [["xmlconf/ibm/not-wf/P78/ibm78n01.ent",98,"860594751c65c6e3764689ceae57afe87b2001dc0565061d54c96dc0b65e7269"]]),
    ("ibm78n02", "8d683d68e66237d9619913825a672d22d1761ef80a7517a08629e22a9e6a0b25", [["xmlconf/ibm/not-wf/P78/ibm78n02.ent",95,"45616b269aafb640f5f7bd47bedbba4f578bc43ba4cf572ef0073d4e7b49b586"]]),
    ("ibm79n01", "90f3be130f878649c890687137368d560fb488a3ac2e3cd4f795ab9988b75bc5", [["xmlconf/ibm/not-wf/P79/ibm79n01.ent",64,"020b8265b302af904eba73db642dac78b6f13df66d2b1178e76c39d69e66c740"]]),
    ("ibm79n02", "4f551a26c91d411f8362e1f6ca3e75bd81f132bf9e976e11b8071b38a8def3ab", [["xmlconf/ibm/not-wf/P79/ibm79n02.ent",89,"8e497f144dd2f82582241eb3c97f6d317f9f7cc4b9f95edee4a44c91215b5bec"]]),
    ("ibm80n01", "1283913eacd1038d502795f519d809adb2c4325692b17f8834828e8e87eac1b0", []),
    ("ibm80n02", "416b661d2eb89967e98a866929b32a4d03f7e9668d1a1828df9d7afd9222f153", []),
    ("ibm80n03", "39bde20d8f8d978875bf5ac5aa7820c15bb4195cb357de86d454c888a558a7cd", []),
    ("ibm80n04", "76fec56f39615b7d6080313c955d1c04329719cd97fca6c20b7fc9c4eacfd991", []),
    ("ibm80n05", "e396fe60a92eafa56ece2d511cb3a6c1c52c5b6854d69bac568f9a4a88e8bf65", []),
    ("ibm80n06", "f4b41ca239e483ca02fd1a35d63407fe6d4ea212cf874270f3bb54349532cb1d", []),
    ("ibm81n01", "228d27fb38755f7550ca218f3f205d06c21a2d9b67a118cf18097acc88a7be41", []),
    ("ibm81n02", "27c2c3abce4ba624c60799924421aa02dc2be60c3a515c47818faf42dd365258", []),
    ("ibm81n03", "7f7958a42b0561e4d7165f84f807b99c1de39bb1af8e99ed608dc8cbc9d9155c", []),
    ("ibm81n04", "1335006ca12e981c95e2b12d84011899c730e6f4af93757ae555a2a992dd1b31", []),
    ("ibm81n05", "a4f5d6f0751359b7c6dd159d63f8e60ae9dbf4a8ba16a36e386df88dd2aa51e9", []),
    ("ibm81n06", "74a61695e98e98608b2984557edbb5407226243a9ca8a8c3d80f7eabdfa56bfe", []),
    ("ibm81n07", "565daa00899e7d534d5d3a4c5b428a3ea9557b00a2a75b7e665a5152d32a3391", []),
    ("ibm81n08", "0b13080fc720b2f432b112bb5d8085bbc22c10b161c858ed4b3ebc90695a7a27", []),
    ("ibm81n09", "b08ed0106bd2543f31873f2515b2ace0eeecd24a398b52c9c68cc4928e8d238d", []),
    ("ibm78v01", "6ae2bf69cd8b65c36c57bf1e8165a8e71edcbbd922bb436b8ba5fa6b4e55ce3d", [["xmlconf/ibm/valid/P78/ibm78v01.ent",84,"cc9e151ed3dc2a4f8cad1a222d9ccebe52cf9e7ca3bcb8ad0de1be109b510788"],["xmlconf/ibm/valid/P78/ibm78v02.ent",76,"a697d528b3e2c389e4e5203ec48db9396a32be720f75dfdac4c4df074a1ae6c8"],["xmlconf/ibm/valid/P78/ibm78v03.ent",56,"074eea2a41233c6756464697a8735803bb333cfa171bd04c58d5f042166673bd"]]),
    ("ibm79v01", "5f3938ba30b8f50f2f7df2221ee9d4354e4b7cdcabe2dbe1faf5afa45e73b8ce", [["xmlconf/ibm/valid/P79/ibm79v01.ent",57,"f1ffaea8f6d05a1e5b70515ce1944b7cd57a69497e0ea1fbfe41bc276979a42e"]]),
):
    production, suffix = stem[3:5], stem[5:]
    category = 'valid' if suffix == 'v01' else 'not-wf'
    uri = f'{category}/P{production}/{stem}.xml'
    case_id = f'ibm-{category}-P{production}-{stem}.xml'
    parameter = production == '79' or (production == '77' and suffix in ('n03', 'n04'))
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'parameter' if parameter else 'general' if production in ('77', '78') else 'none',
             'SECTIONS': '4.3.1' if production == '77' else '4.3.2' if production in ('78', '79') else '4.3.3'}
    if production == '78' and category == 'valid':
        attrs['OUTPUT'] = 'valid/P78/out/ibm78v01.xml'
    rationale = {
        'ibm77n01': 'The initial TextDecl puts version after encoding; [77] permits VersionInfo only before required EncodingDecl.',
        'ibm77n02': 'Initial <?XML is not the case-sensitive <?xml opener of [77]. It cannot instead be a PI: [17] excludes every case variant of the reserved xml target.',
        'ibm77n03': 'The external PE starts with <?xml encoding="UTF-8">: [77] requires ?>, not >.',
        'ibm77n04': 'The external PE starts with <?xml encoding="UTF-8" then CRLF and a comment; the required ?> is absent.',
        'ibm78n01': 'The referenced external GENERAL entity has CRLF, a comment and ANY CONTENT before a locally legal <?xml  version="1.0" encoding="UTF8"?>. [77] syntax is satisfied locally, but section 4.3.1 forbids this noninitial placement. [78] cannot consume it as content: [17] forbids the reserved xml PI target.',
        'ibm78n02': 'The referenced external GENERAL entity has a physical initial CRLF before locally legal <?xml  version="1.0" encoding="UTF8"?>. Even whitespace prevents initial placement under section 4.3.1; [78] content cannot consume a reserved xml PI target under [17].',
        'ibm79n01': 'The referenced external PE has physical CRLF and a comment before locally legal <?xml encoding="UTF8"?>. Section 4.3.1 forbids that placement. As DeclSep its replacement must match [31] extSubsetDecl under WFC PE Between Declarations; the late declaration cannot be [31] markup or a PI with reserved xml target [17].',
        'ibm79n02': 'The referenced external PE has physical initial CRLF before locally legal <?xml version="1.0" encoding="UTF8"?>. Section 4.3.1 forbids that placement. As DeclSep its replacement fails [31] and WFC PE Between Declarations, not a nonexistent [79] or GENERAL-entity [78]. The catalog comment misnames ibm78n02.ent; actual reference is ibm79n02.ent.',
        'ibm78v01': 'All three referenced entities are external GENERAL parsed entities satisfying [78]: epe1 and epe2 begin with legal [77] declarations using single and double quoted utf-8; their remaining text matches content. epe3 has no TextDecl and its plain text is legal content. VersionInfo is optional; EncodingDecl is required when TextDecl is present.',
        'ibm79v01': 'The referenced external PE has no initial TextDecl;  it supplies complete name and notebook ELEMENT declarations matching [31]. As DeclSep its replacement satisfies [31] and WFC PE Between Declarations. Section 4.3.2 says parameter entities are well-formed by definition; [78] applies only to external GENERAL parsed entities.',
    }.get(stem)
    if production == '80':
        rationale = {
            'n01': 'Required initial S before encoding is absent after version="1.0".',
            'n02': 'encoding "UTF-8" lacks Eq (=).',
            'n03': 'encoding= has neither a quoted EncName nor an encoding name.',
            'n04': 'The quoted "UTF-8" precedes encoding=, reversing [80] order.',
            'n05': 'The quoted "UTF-8" precedes =encoding, reversing [80] order.',
            'n06': 'Uppercase Encoding is not the exact lowercase encoding keyword.',
        }[suffix] + ' This violates [80] inside the document XMLDecl [23], not a TextDecl.'
    elif production == '81':
        value = ('_UTF-8', '-UTF-8', '.UTF-8', '8-UTF', 'UTF~8', 'UTF#8', 'UTF:8', 'UTF/8', 'UTF;8')[int(suffix[1:]) - 1]
        rationale = (f'EncName "{value}" violates [81]: ' +
                     ('the first character must be ASCII A–Z or a–z.' if int(suffix[1:]) <= 4 else
                      'the subsequent character is outside ASCII letters, digits, dot, underscore and hyphen.') +
                     ' Consequently the containing [80] EncodingDecl and [23] XMLDecl fail.')
    if parameter:
        rationale += ' Section 4.4.8 PE inclusion adds leading/trailing space to replacement text, not physical source bytes; padding does not move a physical TextDecl or invalidate a legal initial declaration. Section 4.3.1 excludes an initial TextDecl from replacement text.'
    rationale += ' Encoding spelling under [80]/[81] is distinct from actual byte decoding, encoding-name recognition or alias support (including UTF8); no decoder verdict is inferred. Static original-byte review only; no runtime, retrieval, validation, diagnostic-order or output-comparison credit. Only catalog-selected OUTPUT is recorded, never guessed or compared.'
    links = []
    key = '31' if production == '79' else production
    ok = category == 'valid'
    if production in ('78', '79'):
        if production == '78' or category != 'valid':
            links.append(('production', '77', True))
        if parameter:
            links.append(('WFC', 'PE-between-Decls', ok))
        if category != 'valid':
            links.append(('production', '17', False))
    elif production == '77':
        links.append(('production', '31' if parameter else '78', False))
        if parameter:
            links.append(('WFC', 'PE-between-Decls', False))
        if suffix == 'n02':
            links.append(('production', '17', False))
    if production == '78' and category == 'valid':
        links.extend([('production', '80', True), ('production', '81', True)])
    if production == '80':
        links.append(('production', '23', False))
    elif production == '81':
        links.extend([('production', '80', False), ('production', '23', False)])
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': key,
        'Expectation': 'production-satisfied' if ok else 'production-violated',
        'Rationale': rationale,
        **({'RequiredCompanions': [{'Member': member, 'Bytes': size, 'Sha256': companion_sha}
                                  for member, size, companion_sha in companions]} if companions else {}),
        'AdditionalRules': [
            {'Kind': kind, 'Key': related,
             'Expectation': ('production-' if kind == 'production' else 'constraint-') +
                            ('satisfied' if satisfied else 'violated'),
             'Rationale': rationale}
            for kind, related, satisfied in links
        ]
    }


# IBM XML 1.0 P82/P83: original notation declarations, no resource companions.
for production, suffix, sha, rationale in (
    ('82', 'n01', '3be444101064d9c76aa36d1d35fa8e2532e73d5377ccdc71e5d596eec0fc1823',
     'The opener <!NOTATIONJPGformat lacks required S after <!NOTATION. The local SYSTEM "JPGFormat" satisfies [75], but cannot repair [82].'),
    ('82', 'n02', '99a787907fa71f104fcaf78d5e4feaff19dab65ffa3d42295bd8c215e8729f43',
     'The intended notation Name is missing. PUBLIC can itself match Name [5], but then the misplaced quoted literal cannot match either identifier alternative of [82]. Locally PUBLIC "-//JPG//DTD//JPGFormat" satisfies [83]; it is not a complete [75] ExternalID, which would also require a SystemLiteral.'),
    ('82', 'n03', '90a9d98f99ca2278d15563870dca2d1496e0aa6f6489fbd4b46b313efd5b5937',
     'JPGformat is followed by S then > with neither ExternalID nor PublicID, so [82] fails.'),
    ('82', 'n04', 'edc27a298e51a2b9d1162cb57c4e7f8958583e27ab3224c19ce98c9c86d6ee04',
     'SYSTEM "JPGFormat" precedes the intended Name JPGformat. SYSTEM can itself match Name [5], but then the misplaced quote cannot start an identifier alternative of [82]. The local SYSTEM "JPGFormat" satisfies [75]; the enclosing declaration does not.'),
    ('82', 'n05', '4810f44c24a3d87c15c096de87edfa0d1fcd52bd8db5d5d02bb7c31a5657ff17',
     'Lowercase <!notation is not the case-sensitive <!NOTATION opener of [82]. The local SYSTEM "JPGFormat" satisfies [75].'),
    ('82', 'n06', '44833add9513d7597d3dfceda9abfcf6c3fc79218b8d46d1e2db825ce940090a',
     'PUBLIC "-//JPG//DTD//JPGFormat" satisfies [83], but no closing > follows it before the next <!ENTITY declaration. The later entity closing > cannot repair [82].'),
    ('82', 'n07', 'e5c3be3b7a4e8fa7524711a05f67c0a79521b59a22b551481bd44a97ffa6510c',
     'The <NOTATION opener lacks ! and fails [82]. The local PUBLIC "-//JPG//DTD//JPGFormat" satisfies [83].'),
    ('82', 'n08', '974f51ea61cdacc10b55ce0702de40f102c7900be31df4c66a7250e1acc14ecf',
     'The local SYSTEM "JPGFormat" satisfies [75], but the extra ! before > is forbidden by the [82] closing envelope.'),
    ('83', 'n01', 'd8b1ccea9bf538bc62943ad00618cccce4295f5f6d92ca41e62db2dc370b47b0',
     'Lowercase public is not the PUBLIC keyword of [83]; neither identifier alternative can complete [82].'),
    ('83', 'n02', '309f8702bac9f5d85e74b4384ffa73903caffb8620abff4fd86b3f528d8b7995',
     'Mixed-case Public is not PUBLIC in [83], and [82] fails locally. Independently, the original bytes begin with r before <?xml, violating document [1]; this is not merely the catalog-comment keyword defect or a diagnostic-order claim.'),
    ('83', 'n03', '3ffed9c71d341b70bfb6dcccb54dc939470abcef499a76c748299f678cb6a566',
     'The quoted public identifier lacks the PUBLIC keyword of [83], so [82] has no matching identifier alternative.'),
    ('83', 'n04', '38f521caba711b3638e51306551afb25d8ca7b9d71da0e0ecc732de3d4cb1b70',
     'PUBLIC is immediately followed by the quote, missing required S in [83]; [82] consequently fails.'),
    ('83', 'n05', 'f71787c49c1762c8f4f56ee0f20b1beca29ee73561762d6378e0a23fe1dbd4fc',
     'PUBLIC followed by S then > has no PubidLiteral required by [83], so [82] fails.'),
    ('83', 'n06', '242b8f4c0ae546b5314a9bd2ef1f40728d4157754b5217452b1f7851b9d6eeca',
     'The quoted literal precedes PUBLIC, reversing [83] order and leaving [82] without a matching identifier alternative.'),
    ('82', 'v01', '20432acd92508e01ba91fe68ffe0e5dee7460e6cb9a5c2db8695c3c24e401b27',
     'The JPGformat notation uses PUBLIC "-//image//notreal", satisfying [83] and [82] without a SystemLiteral. The ENTITY #REQUIRED attribute entatt1 has explicit value unparsed1, not an entity reference or default. Its Name identifies the declared unparsed entity, satisfying ENTITY Name; NDATA JPGformat names the declared notation, satisfying Notation Declared. JPGformat is declared only once, satisfying Unique Notation Name. Catalog-selected historical OUTPUT is 122 bytes, retaining the notation and explicit attribute; it is not a retrieval requirement or an executable/output-comparison oracle.'),
):
    category = 'valid' if suffix == 'v01' else 'not-wf'
    stem = f'ibm{production}{suffix}'
    uri = f'{category}/P{production}/{stem}.xml'
    case_id = f'ibm-{category}-P{production}-{stem}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'none', 'SECTIONS': '4.7'}
    ok = category == 'valid'
    if ok:
        attrs['OUTPUT'] = 'valid/P82/out/ibm82v01.xml'
    rationale += (' PublicID [83] requires only PUBLIC S PubidLiteral, unlike the PUBLIC alternative of ExternalID [75]; no SystemLiteral is required for a notation PublicID.'
                  ' Static original-byte relevance only; no parser, validation, diagnostic-order, retrieval or output-comparison verdict. Notation identifiers and image.jpg authorize no companions or fetches.')
    links = []
    if production == '83':
        links.append(('production', '82', False))
        if suffix == 'n02':
            links.append(('production', '1', False))
    elif ok:
        links = [('production', '83', True), ('VC', 'entname', True),
                 ('VC', 'not-declared', True), ('VC', 'UniqueNotationName', True)]
    elif suffix in ('n01', 'n04', 'n05', 'n08'):
        links.append(('production', '75', True))
    elif suffix in ('n02', 'n06', 'n07'):
        links.append(('production', '83', True))
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri,
        'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': production,
        'Expectation': 'production-satisfied' if ok else 'production-violated',
        'Rationale': rationale,
        'AdditionalRules': [
            {'Kind': kind, 'Key': key,
             'Expectation': ('production-' if kind == 'production' else 'constraint-') +
                            ('satisfied' if satisfied else 'violated'),
             'Rationale': rationale}
            for kind, key, satisfied in links
        ]
    }


# Original IBM XML10 P09/P10: finite literal grammar, not validator coverage.
for production, suffix, sha, output_bytes, output_sha, rationale in (
    ('09', 'n01', 'c1316ee094d97bf384a755e09ffe1470cea371579f271cb2dc5224558aa71e74', 0, None,
     "Snow%Man contains a bare percent, not a well-spelled PEReference %Man;. EntityValue [9] and PEReference [69] fail; this is not an undeclared-entity verdict."),
    ('09', 'n02', '8527eb6fd147fff30a28ba332ab74465a696a0d42a06e429b3fd97123a311980', 0, None,
     "Snow&Man contains a bare ampersand without semicolon, not a well-spelled undeclared &Man;. EntityValue [9] and Reference [67]/EntityRef [68] syntax fail."),
    ('09', 'n03', 'e6c35eef79f7f306ef7be554f193a1cd4e8f5a80cc0a31425d78df1307f00d86', 0, None,
     "The quoted prefix \"Snow\" satisfies EntityValue [9]. The following Man\" makes the enclosing GEDecl [71] malformed; do not label the legal prefix a [9] violation."),
    ('09', 'n04', '8bfb91219683e49e61967e2913978c237b42abd22481e9b1767ee0056131501d', 0, None,
     "The opening double quote before SnowMan has no closing quote anywhere in the remaining input; > is legal EntityValue data, not a literal delimiter. EntityValue [9] cannot complete."),
    ('10', 'n01', '383dd5f9f205b0ec70d23594a2b00a11edf4b313abdd49883e373cf6b7e004cd', 0, None,
     "Double-quoted Snow<Man contains forbidden literal < in AttValue [10]; this is not a reference-produced character."),
    ('10', 'n02', 'ece554012ff1543fe8f76218dbb1992ba91e84197f139e78802b85c12ee5afac', 0, None,
     "Snow&Man has a bare ampersand without semicolon: malformed Reference [67]/EntityRef [68], not a well-spelled undeclared &Man;."),
    ('10', 'n03', '76a1e9ecc48c874de53e22d7d9c04a661128c4c0c3bbe02768fd514096c0de64', 0, None,
     "The prefix first=\"Snow\" has a legal AttValue [10]. The following Man\" lacks the required attribute separation/assignment and makes the enclosing STag [40] malformed."),
    ('10', 'n04', '2ea34a97ede33dcb422793ea1354857e95c2b8d8eb63087a66f7925f3cdcd9af', 0, None,
     "The double-quoted attribute never closes. The first > is legal AttValue data, not a closing quote or tag end while inside the literal. The later literal < of </student> is forbidden before a valid tag end can be recognized; [10] and [40] cannot complete."),
    ('10', 'n05', '2cf123b46b4673bb715e1e29523da90a7b2712a60a9eef359580d709dbd0438d', 0, None,
     "Single-quoted Snow<Man contains forbidden literal < in AttValue [10]."),
    ('10', 'n06', 'd422608e7ea46634174a98dd05d71254b2b1aabb40da1d6710b85efb88305583', 0, None,
     "Single-quoted Snow&Man has a bare ampersand without semicolon, not a well-spelled undeclared reference."),
    ('10', 'n07', '76a1e9ecc48c874de53e22d7d9c04a661128c4c0c3bbe02768fd514096c0de64', 0, None,
     "Despite the catalog/comment intent, these bytes equal n03: first=\"Snow\" is a legal double-quoted AttValue [10], followed by Man\" that makes STag [40] malformed; this is not a single-quote case."),
    ('10', 'n08', '4308b1bb95c907777309e6572360845ffe21e3b618283ee44070f646ea61ec41', 0, None,
     "The single-quoted attribute never closes. The first > is legal AttValue data, not a delimiter; the later literal < in </student> is forbidden while still in the literal, before a valid tag end. Both [10] and [40] cannot complete."),
    ('09', 'v01', '477482584a9b166756d3d1d638e792b09e9e9a73cb970b101231f989ecec9702', 32, 'e36d12e19cdb012dec2bc501abb8eecb90c3fab0c8bcccc3b9bfb4f2d621979e',
     "Empty double-quoted EntityValue satisfies [9]; FullName expands to empty text, leaving My Name is . in content."),
    ('09', 'v02', '126480a92e92b1d3ae7413388f4ba83f6286bcd63e7df06f59aadbacecd40b44', 39, '1bd38c87f16f322a65fac804ffc91ba3f18e2a67d054542511a4b0a70eaa618a',
     "Double-quoted SnowMan satisfies [9] and expands as ordinary text."),
    ('09', 'v03', '01a863844c93603db33c14a0e9851b50ee3a32d7c866be1e1f137d6fe6ad31ad', 55, '7df6e7ad865901900cd5f55293cf014da54b59dbd1667281e30e8131262494fb',
     "The required ibm09v03.dtd declares PE FullName as first , last and GE Name as \"%FullName;\". Section 4.4.5 includes the PE in the literal without the padding spaces of 4.4.8; Name then expands in content to first , last. Nonvalidating processors may omit the external subset."),
    ('09', 'v04', '3c3070dba8d3237322c5d57d0ed5f1c223c2795b70a4939f3ea712e8e1f7d5c9', 39, '1bd38c87f16f322a65fac804ffc91ba3f18e2a67d054542511a4b0a70eaa618a',
     "FullName has EntityValue \"&RealName;\". Section 4.4.7 bypasses this GE reference at declaration time, retaining its spelling; later content expansion resolves FullName then RealName to SnowMan."),
    ('09', 'v05', 'c57f2ad324b48981a2a89c30151e3460c843aaf14593f610ced05d585302aef5', 257, '1b1d23d751f8b755da67fa0d3ab4abf7214da575f224b65910f0bbf9309f1e06',
     "The required companion is student.dtd, not ibm09v05.dtd. Its combine EntityValue includes internal PE FullName repeatedly without padding (4.4.5/4.4.8); GE references &Age; and &Status; are bypassed (4.4.7) then expanded in content. The literal CRLF plus two actual tabs before &Status; normalizes to LF U+000A followed by two U+0009, not backslash escapes or attribute-space normalization. The historical output spells those characters as &#10;&#9;&#9;. Nonvalidating processors may omit the external subset."),
    ('10', 'v01', '49eca7a19ad447f076e7e60541fa23e5ed0723c8c5a00febbe67b53c6fd80919', 58, '6ceea73e9b22a980c5093bd54c39c7abcaf5c69c1c56cc766ab9c2b0450d795d',
     "Empty double-quoted first and last satisfy AttValue [10]. The empty mylast GE is referenced in content, not in either attribute."),
    ('10', 'v02', '10f3d52a7fee7fe68d12eaba229d30c3650aa0d588861729dfe8e5cb9f54e8e2', 58, '6ceea73e9b22a980c5093bd54c39c7abcaf5c69c1c56cc766ab9c2b0450d795d',
     "Empty single-quoted first and last satisfy AttValue [10]. The empty mylast GE is referenced in content."),
    ('10', 'v03', '83104940eb16b978260f359a8b79d32c8ee9fa0304a072a8b5d037844f0ec87a', 66, 'aa2f84d0ee3fc9ee9df94fb00a15e42e962212284e6119a7ab8c3b725bd530c9',
     "The apostrophe after Snow in the double-quoted first attribute is legal data. The mylast EntityValue also contains an apostrophe; content expansion yields Man followed by that character."),
    ('10', 'v04', '2a15b360727b319a56e8b376d093058132e1d63ea1b4c222eb74d03b852575cc', 76, '74672c4c5585ce9951ecb233529bfbc85637f0187d4c549b21e5e0c070310bcf',
     "The actual double quote in single-quoted first is legal data; mylast likewise contains an actual double quote in its single-quoted EntityValue."),
    ('10', 'v05', '49681224ea68898c9109767e3ffc85e9d5e75b12ea03a5c132ae4393cb900109', 68, 'd1bbc7d15784a8bbaf3a545d2e8227837335d71894fb361539916bb66d3702d7',
     "first references &myfirst; but the double-quoted last attribute contains literal mylast; text without an ampersand, not an entity reference. In the declaration of mylast, &myfirst; is bypassed, then expanded when &mylast; is used in content."),
    ('10', 'v06', 'c97973b5c8c62694588d669a06bbf89a42f6102c0d183a119c3c52271d6379e5', 69, '32b9db62ca5bf384d1b74889c21f665e237a752e580bce32746e0ee0cac267b1',
     "Single-quoted first and last contain GE references. The nested &myfirst; in mylast is bypassed at declaration and expanded on use, giving Snow Man for last."),
    ('10', 'v07', 'c71f2708205c98444f3d8d9c0ee1715a32d10e55276dc1d6ad2c1cb0105ae133', 216, '8a1e04add427c9f47b8031f0c6021aa60c7bd4fcff614880463cff8933ee017d',
     "Double-quoted first combines literal text, GE references and &#x31;/&#x63; giving actual characters 1 and c. Nested references expand repeatedly; mymiddle; in mylast lacks an ampersand and remains literal, despite the declared mymiddle entity."),
    ('10', 'v08', 'c73beeab39deb393e8f495646af168fca66c3cbc3f74ea8deb6e0afee5b9ebf2', 224, '080f7ca9fb4e9eb2f306ea4038c01cb4cc724e0245e414fb51264a1bdcf8f511',
     "Single-quoted first combines GE references with &#x22; producing actual U+0022 double quotes as data, not delimiters. The character references are included under 4.4.2; even a literal U+0022 would not close this single-quoted value. Nested &myfirst; expands, while bare mymiddle; stays literal. Historical OUTPUT escapes double quotes as &quot;."),
):
    category = 'valid' if suffix.startswith('v') else 'not-wf'
    stem = f'ibm{production}{suffix}'
    uri = f'{category}/P{production}/{stem}.xml'
    case_id = f'ibm-{category}-P{production}-{stem}.xml'
    attrs = {'URI': uri, 'TYPE': category, 'ID': case_id,
             'ENTITIES': 'parameter' if production == '09' and suffix in ('v03', 'v05') else 'none',
             'SECTIONS': '2.3'}
    if output_sha:
        attrs['OUTPUT'] = f'valid/P{production}/out/{stem}.xml'
        rationale += (f' Catalog-selected historical OUTPUT xmlconf/ibm/{attrs["OUTPUT"]}: '
                      f'{output_bytes} bytes, SHA-256 {output_sha}; not a comparison oracle.')
    companions = []
    if production == '09' and suffix in ('v03', 'v05'):
        name, size, companion_sha = (
            ('ibm09v03.dtd', 146, 'b9f1feec2806e84ade2c5f2c36666bd186a7fbbe006c25f7c9975d85cda22d4d')
            if suffix == 'v03' else
            ('student.dtd', 232, '8a4802449468b732d2266b3f6538f799509c6af7148475c7c140a18537f13b8c'))
        companions = [{'Member': 'xmlconf/ibm/valid/P09/' + name,
                       'Bytes': size, 'Sha256': companion_sha}]
    ok = category == 'valid' or suffix == 'n03' or (production == '10' and suffix == 'n07')
    links = []
    if category == 'not-wf' and (suffix == 'n03' or production == '10'):
        links.append(('71' if production == '09' else '40', False))
    if suffix in ('n02', 'n06'):
        links.extend([('67', False), ('68', False)])
    if production == '09' and suffix == 'n01':
        links.append(('69', False))
    rationale += (' Original files use actual CRLF line endings; hashes pin original bytes, not normalized text.'
                  ' Static grammar relevance only; no parser, validation, diagnostic-order, retrieval or execution verdict.')
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/ibm/' + uri, 'Catalog': f'xmlconf/ibm/ibm_oasis_{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': companions, 'Kind': 'production', 'Key': str(int(production)),
        'Expectation': 'production-satisfied' if ok else 'production-violated',
        'Rationale': rationale,
        'AdditionalRules': [
            {'Kind': 'production', 'Key': key,
             'Expectation': 'production-satisfied' if satisfied else 'production-violated',
             'Rationale': rationale}
            for key, satisfied in links]
    }


# XMLTEST tokenized attributes: section 3.3.3 prose is not a rule key.
for number, sha, output_bytes, output_sha, rationale in (
    ('058', '39bbe31e5a853122a02f4913b87e636c92b26427b953d195b4311def1f615cfe',
     20, 'b0864d0a531a9fc009e5352ed0cc5940720189057d65f7ed13c47476597bb755',
     'Explicit a1 NMTOKENS #IMPLIED has literal leading/trailing spaces and tabs around 1 and 2, not character references. Section 3.3.3 maps literal whitespace to U+0020, then non-CDATA normalization trims and collapses U+0020 runs to give 1 2. This matches [8] Nmtokens; each digit is a [7] Nmtoken, not a Name.'),
    ('073', '93d9f5d7e9e04fde822f6e79ecafbf82ab4357ba910bdb2af2fc09aed114a7ed',
     11, 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191',
     'The declaration a IDREFS #IMPLIED satisfies [52], [56] and [60]. Attribute a is absent in <doc></doc>; #IMPLIED supplies no default. This is declaration syntax only, not an actual [6] Names value, IDREF reference resolution, or Name Token VC evidence.'),
    ('095', '47ff460f33dded1f61b5568606de09278ffbeb9d0459ffdd793ffd6d02b0d24e',
     21, 'e5b641d228f3c2cb1580e06b70617235bb4007d3330e0c8c2c8bb0f6e58d985b',
     'The first a1 declaration is CDATA #IMPLIED; section 3.3 makes that binding effective and ignores the subsequent NMTOKENS declaration. The later keyword still lexically satisfies [56], not an effective tokenized type. Explicit a1="1  2" retains two literal U+0020 spaces under CDATA normalization. Despite the catalog description, this is not an effective [8] Nmtokens value or Name Token VC witness.'),
    ('096', '2e1bf00ea9a490d8b4ebf57267fb08009c6e4f3f908f4fe97da7af9d329d3608',
     20, 'b0864d0a531a9fc009e5352ed0cc5940720189057d65f7ed13c47476597bb755',
     'Attribute a1 is absent from the instance; its NMTOKENS default contains literal spaces and tabs around 1 and 2, not references. Section 3.3.2 supplies the default and section 3.3.3 maps literal whitespace to U+0020, then non-CDATA trimming and collapse give 1 2. The normalized default matches [8] Nmtokens and each digit matches [7] Nmtoken, not Name.'),
    ('111', '70a0207bccf5a1b6258cf660be90f368f6e5d477da4c97e3b706c3ddc7062f67',
     19, '1b95ade1bd056634666ffe8e9c520a0f73984ee9cf8218bec810bf49a3150494',
     'Explicit a NMTOKENS #IMPLIED is "&#32;x&#32;&#32;y&#32;": these are character references, not literal whitespace. Section 3.3.3 appends each referenced U+0020, then the non-CDATA trim/collapse step yields x y. Thus [8] Nmtokens and its [7] Nmtoken components satisfy VC Name Token; reference-origin spaces are not exempt from that final collapse.'),
):
    case_id = 'valid-sa-' + number
    uri = f'valid/sa/{number}.xml'
    attrs = {'TYPE': 'valid', 'ENTITIES': 'none', 'ID': case_id, 'URI': uri,
             'SECTIONS': '3.3 3.3.1 [52] [56]' if number == '073' else '3.3.3',
             'OUTPUT': f'valid/sa/out/{number}.xml',
             # Preserve catalog DTD defaults for the effective-attribute join.
             'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}
    rationale += (f' Historical catalog OUTPUT xmlconf/xmltest/{attrs["OUTPUT"]}: '
                  f'{output_bytes} bytes, SHA-256 {output_sha}. '
                  'Static original-byte relevance only; no parser, validation, output comparison or execution credit.')
    links = [('production', '52'), ('production', '60')]
    if number == '095':
        links.append(('production', '55'))
    elif number != '073':
        links.extend([('production', '8'), ('production', '7'), ('VC', 'nmtok')])
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/xmltest/' + uri, 'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [],
        'Kind': 'production', 'Key': '56', 'Expectation': 'production-satisfied',
        'Rationale': rationale,
        'AdditionalRules': [
            {'Kind': kind, 'Key': key,
             'Expectation': 'constraint-satisfied' if kind == 'VC' else 'production-satisfied',
             **({'RequiresValidation': True} if key in ('7', '8') else {}),
             'Rationale': rationale}
            for kind, key in links
        ]
    }




# Original OASIS literal controls: UTF-16 content versus UTF-8 prolog position.
for production, number, sha in (
    ('02', 1, 'c1cd0422f5f7090b91c6bc6156e0d8f943f522d7b09cbb204886328f91f4c23e'),
    ('02', 2, '665f6d2c602b44622f11a6d9b5312e65bcbbb2fe2dcec3a1b94f6be178c7d2aa'),
    ('02', 3, '2e34626c4a6c425c81c94e18334ecc5827881209466dc0dff50747603b15a25f'),
    ('02', 4, '40e23102c5372b581e2433f7f61cd6e4547cc1f7e8fde8a1ed51124df62793aa'),
    ('02', 5, 'fc09a68ef98161a0879506c5d5c0ef920a6c8824e5d881b94cebaab1e2159578'),
    ('02', 6, '0ed35000c2a7b8b47d6eb5eee7743bffc5348f89928fa02a9f93e4fd5e48bbf9'),
    ('02', 7, '140d6283ebb071ce293680ef3279916e40f2e01451c509877ad68baf4fadce0d'),
    ('02', 8, 'b42d9037203a5a93a2d0d226fceb99c8aab4c8c5b253c1648f6cfa314008801b'),
    ('02', 9, '5d00b5b624202edc89c2e38b57d99c3864af9bf81b196c0c6837341e45ed2799'),
    ('02', 10, 'e6f476b02efd1a53e3e561c2abf6f55d999a85136571139ea13239ab00b8d608'),
    ('02', 11, '25089555865bacd4d5fea321656ec23428cf8d6d476ad3825530e5afc1c23135'),
    ('02', 12, '4831b7730f905f629387874320deb36cb6e5051b90663f06b2877fe1974a90b3'),
    ('02', 13, 'a70b22b992637d0757bd793ed35a1ad449d010ea88633a95a612c0b9e7ec11e9'),
    ('02', 14, 'af2ac56fc53555e1a38971c1e593e188a4f2d0fd93170237eb89f0a6e9b52c86'),
    ('02', 15, '54672bf14a909ecd859628c51a1880c583a21d4dd90368bc85d05ffea1443d32'),
    ('02', 16, 'a4efba58bcf4e0a0263b4a458ecffa81ef32697208b5af65b78f71263b343874'),
    ('02', 17, '9de9d77915632619875b895399f30c4a41bde5506acd5c9e14b4e969c1e587ec'),
    ('02', 18, 'd0a3b5064ce6d9da521aae8f0b45e9fa372718f0b4a6beddcdceae58b7c38844'),
    ('02', 19, 'a05c58460d03fbc9fca62797d0b2fd276f0d6c42c454611ff396a8d8c968eefc'),
    ('02', 20, '0254cd69b76f5e71eb328ad664e05c747adecddab8d3f171cc165a8c7616ee38'),
    ('02', 21, '4bd84d5d14f217cd80035698aaab83312cea0b4743e0ed6662d0f940291e1c08'),
    ('02', 22, '359fef8ddc6928aab663112e7e91af8166538d3a1444cc39f69eed0d230dc886'),
    ('02', 23, '0518900163d661302bcd5245f72578db830855b2eef548fb782ec6b9943804f6'),
    ('02', 24, 'b57677ca5e04c0cf3c61877a34e0f09ab7a7e4749ffdded91adbacac6cb65698'),
    ('02', 25, '6b06519f2c0a8fe3f3527137565751f50b7c6ffc8496d6dbf156c53cf7524b42'),
    ('02', 26, '06b4562b8ecd7eea62fafa7c96c9700882254acf622e9687d0f51cd61e41b54f'),
    ('02', 27, '3dd1ef6487cec8812433af23438c6905da8950dadc5b2bf87212d1f790d502ba'),
    ('02', 28, 'cbd3ff301ca87342a4991565ee0aa07b778a3bc40a27d28f435e4a3900a023d8'),
    ('02', 29, 'da03bd67c10c600e17f29beea332207ef975d3ce134dd6b3f6e5f5f9840c7720'),
    ('02', 30, 'e5f67829fd91e431e9b8b027deb85e61baf24265b448bb7c38a9914c94b08016'),
    ('02', 31, '54876cbf06acfa533918791104d1c5f15af242ced5ff2257bd3b3f81413c5b75'),
    ('03', 1, 'e74340b284574b3577a1a42318b11a94858dc093a308e7bbe53da623d00e522e'),
    ('03', 2, '1bbe92be0a8f23ec5a9545972e32300cd03247e74f8eb6ec30ddc3866e051ab3'),
    ('03', 3, '641c0f77f370a4905b63e93a04bf2f027f30ce0a3d04962eafba2018a6157977'),
    ('03', 4, '6dccd8f27322ba19ab3f5f42424931fe11950b8aad72b10e5c53cdc4e2ae1159'),
    ('03', 5, '88ff88b606f044b498de7b6e9a0a0eb55bed5c7baa3d319e7e1bef1f2cea3c60'),
    ('03', 7, 'db9cffc9807dd764de1a959c59b553e4af349f2cae7db9c06c9b0848c0f53742'),
    ('03', 8, '5da22f72c6e3b935df4ea62d91bd57475efa06ec4387e1855c2f38cb4b8462fb'),
    ('03', 9, 'cb6a9aee62b51f4646b201de14f17618678a6b301392c2f038535b494362579c'),
    ('03', 10, '9fe9df2284b7420ec96cc3b362b48e019171f5635d75fb9abad862053db9db7d'),
    ('03', 11, 'd066ec27714be6391a7ff041e59d32d5759fb3182278243356f41b8afc87a0a3'),
    ('03', 12, '4d64d4c4c76fe2b1781c68c3d9778c64edc37a80885ea23eb708349c3c26588d'),
    ('03', 13, '335f3faf5f31b703c82c02704bc3e4d50de5a73a79e45c2731f8c2d7b0ce9c4f'),
    ('03', 14, '8d7f10ca7a31cb24da7f21118864b240998f24ca06242005c68e4a9e11ea19d0'),
    ('03', 15, '93970c30aba257d6c092b26be169fb201c8d5856ef6214fed07982c45b31113a'),
    ('03', 16, 'ac0d18301f3d9db30081eb19db21e2017e9c87b1486637f5a856d7bc781b456f'),
    ('03', 17, 'cbdfb9732e1a8622fd0e6424d0763de03c8a77b47f61e089430a0119bdebcbd6'),
    ('03', 18, '81cde841d064b66d0b6481d2bbb4c217b4a6dcd6ff9b15e69e5323a56a9513f4'),
    ('03', 19, 'e84bc1e505e92f82b086a97281c0e5cb1c41ead22b0f902db7f3fe1ef1e60754'),
    ('03', 20, '5a0a523addcd8ee0e16aa68118a5e37aa762a51b41775b0f5f49f50ef030cc33'),
    ('03', 21, 'd71ce70f2c0544171c72ad129b5b0d905ed96e01a21ff7ae435c3d1b41f35b7f'),
    ('03', 22, '60e2145bcfceec267f9d47b3aa5331856c358d38d9d2168c904c008fdf4fa92d'),
    ('03', 23, '957466c3ec5f8728cc853c678ef99786b84415b05a32f8f02c46ee94edbfe3d8'),
    ('03', 24, '2497f7960a29c866ce2c25d5572f22a72c8e430bfbb625c42d13ace7c1e921ef'),
    ('03', 25, 'c1d84e3de29bec9b0926a9de9d259974e600009487044acf741655b201531b9f'),
    ('03', 26, '12d866c0b259cd5275515e014d5401c599caf4b20f9c8c1a173111178ea1211c'),
    ('03', 27, '7c2ea659f6dc3b3f8e7d4f697c25d204ab909996f00a1bae74bd7905218f62a8'),
    ('03', 28, 'd3023c88e695c5687077fffd530b379670247117067b98aff913bf3a70cb9e5b'),
    ('03', 29, 'e026489ab4ef514b9de315a8b403247a27dafed1c19a9f6ec37074c6fcaaea6c'),
):
    case_id = f'o-p{production}fail{number}'
    uri = f'p{production}fail{number}.xml'
    scalar = (number - 1 if number <= 9 else number + 1) if number <= 29 else (
        0xFFFE if number == 30 else 0xFFFF)
    rationale = (
        f'Original FF FE BOM selects UTF-16LE; the literal U+{scalar:04X} is between <doc> and </doc>. '
        if production == '02' else
        f'Original initial byte {scalar:02X} decodes as U+{scalar:04X} in UTF-8 before <doc/>. '
    ) + (
        'Decoding succeeds; this scalar is excluded by Fifth Edition [2] Char. '
        'This is a literal character, not a reference, surrogate or malformed code-unit sequence. '
    )
    links = []
    if production == '03':
        rationale += (
            'It also cannot match [3] S, so it cannot supply [27] Misc in the [22] prolog. '
            'The catalog whitespace citation is retained, but these originals are not valid Char-but-not-S samples. '
            'They do not exercise element content, tag separators or attribute normalization. '
        )
        links = [{'Kind': 'production', 'Key': key, 'Expectation': 'production-violated',
                  'Rationale': 'The illegal initial control is neither S, comment nor PI and cannot form prolog Misc; this is source context, not a diagnostic-order claim.'}
                 for key in ('3', '27', '22')]
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/oasis/' + uri, 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': {'TYPE': 'not-wf', 'SECTIONS': '2.2 [2]' if production == '02' else '2.3 [3]',
                              'ID': case_id, 'URI': uri, 'ENTITIES': 'none',
                              'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'},
        'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': '2',
        'Expectation': 'production-violated', 'AdditionalRules': links,
        'Rationale': rationale + 'No external dependency or OUTPUT is selected. Original catalog TYPE and edition-unspecified SECTIONS are retained. Static original-byte relevance only; no parser, validation, diagnostic-order or execution credit.'
    }


CURATED_PRODUCTIONS['o-p03pass1'] = {
    'Member': 'xmlconf/oasis/p03pass1.xml', 'Catalog': 'xmlconf/oasis/oasis.xml',
    'CatalogAttributes': {'TYPE': 'invalid', 'SECTIONS': '2.3 [3]',
                          'ID': 'o-p03pass1', 'URI': 'p03pass1.xml',
                          'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'},
    'Sha256': 'aa0a4b857912c027f6b457e2c9fd33d019a330be5c409c388f75b5edbe5cf3e9', 'Profile': 'XML10-ed5',
    'RequiredCompanions': [], 'Kind': 'production', 'Key': '3',
    'Expectation': 'production-satisfied',
    'Rationale': 'Original bytes are TAB CR LF SPACE followed by <doc/>. All are legal Char; section 2.11 folds CR LF to LF before grammar, leaving S. Leading whitespace is prolog Misc, not element content. No DTD or element declaration exists: TYPE=invalid concerns validity, not an S or document-grammar violation. Section 2.8 requires a DTD for validity. No OUTPUT or external companion is selected. Static original-byte relevance only; no parsing, validation, output-comparison or execution credit.',
    'AdditionalRules': [
        {'Kind': 'production', 'Key': key, 'Expectation': 'production-satisfied',
         'Rationale': 'The legal leading S forms prolog Misc and <doc/> supplies the single empty root; no doctype is required by well-formed document grammar.'}
        for key in ('2', '27', '22', '44', '1')
    ] + [{'Kind': 'VC', 'Key': 'elementvalid', 'Expectation': 'constraint-violated',
          'Rationale': 'The root doc has no element declaration. This validity defect does not negate locally satisfied S or well-formed document grammar; no validating execution is claimed.'}]
}


# Original XMLTEST positive Char selections, retaining their actual content/name roles.
for number, sha, output_bytes, output_sha, rationale in (
    (49, '64abd7e7d104031c2ef8c975f3240661557bde04f46108b66ea2e25d17c9d358',
     13, '25ed7b2f0fae37af47392145b0a9497b3b6bbfcebdbeac8fe98c3a5223f6187a',
     'FF FE selects UTF-16LE; literal U+00A3 is doc character data.'),
    (50, '7650e8370a5a11705223bbe501bfc8e1bdd407e9d8bcaed58cc8b9f808cd79d5',
     26, 'ae9b20a442f4a01973c6c6e7d3999b2ef56b834aabc835981bcc38497e8eebf0',
     'FF FE selects UTF-16LE; U+0E40 U+0E08 U+0E21 U+0E2A U+0E4C are doc character data.'),
    (51, '9d943b6b0c3b9f945c45529cd6b65c0faa2772e1b42ed34de399d0e4c70dea29',
     35, 'a552b2e6860bdf01185ca29d45fdba8ee80fdd03e3ffb038c2d46ded0e379fec',
     'FF FE selects UTF-16LE; U+0E40 U+0E08 U+0E21 U+0E2A U+0E4C spell the doctype, element declaration and matching start/end Names, not character data. Fifth Edition [4] admits all five as NameStartChar (including U+0E4C), hence [4a] and [5] are satisfied.'),
    (52, 'aead6e1cfdf115f622cd53aa621d171ae718c12fb0ddeac264e00085e27333bd',
     19, '69132115e729a3811b51cad1d934aae826e7212b7b5aad007a6b4860f3aa2ac3',
     'BOM-less UTF-8 F0 90 80 80 and F4 8F BF BD decode to U+10000 and U+10FFFD in doc character data. These are legal supplementary Char, not surrogate literals or malformed UTF-8.'),
):
    case_id = f'valid-sa-{number:03}'
    uri = f'valid/sa/{number:03}.xml'
    rationale += (
        ' All sampled scalars satisfy [2] Char but none is [3] S. Their actual name/content positions do not require S. '
        'The internal DTD declares the actual root with (#PCDATA); no external entity or companion is needed. '
        f'Historical selected OUTPUT xmlconf/xmltest/valid/sa/out/{number:03}.xml is UTF-8, {output_bytes} bytes, SHA-256 {output_sha}; '
        'it retains the corresponding name/content scalars without the DTD or surrounding CRLF. '
        'Static original-byte relevance only; no parser, validation, decoder-support or output-comparison execution credit.'
    )
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/xmltest/' + uri, 'Catalog': 'xmlconf/xmltest/xmltest.xml',
        'CatalogAttributes': {'TYPE': 'valid', 'ENTITIES': 'none', 'ID': case_id,
                              'URI': uri, 'SECTIONS': '2.2 [2]',
                              'OUTPUT': f'valid/sa/out/{number:03}.xml',
                              'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'RequiredCompanions': [],
        'Kind': 'production', 'Key': '2', 'Expectation': 'production-satisfied',
        'Rationale': rationale,
        'AdditionalRules': [{'Kind': 'production', 'Key': key,
                             'Expectation': 'production-satisfied', 'Rationale': rationale}
                            for key in (('4', '4a', '5') if number == 51 else ('14', '43'))]
    }


# Original Sun encoding spellings and BOM-bearing UTF-16 documents. encoding01
# deliberately remains in CURATED_TRANSPORT with its existing report shape.
for case_id, sha, rationale in (
    ('encoding02', '709f29440136679baf43de05b1b3253d8811180ebe29cbfb03f7691170acb603',
     'The literal encoding name a/b contains a forbidden slash.'),
    ('encoding03', '4943e48ecf3b1e345c8b65b4974e913c20bb45f3bd26d703c4a94c5157bc3304',
     'The declaration literally spells just&#41;word. EncodingDecl is not AttValue: &#41; is not recognized or expanded as a character reference here; its ampersand, hash and semicolon are forbidden EncName characters.'),
    ('encoding04', '4eb910d0d1ce19f7d9b6c0b29ec2813d94689f726a88167379ac842262f21e78',
     'The literal encoding name utf:8 contains a forbidden colon.'),
    ('encoding05', '92f2ae372c516992c880cf9516d77fa60d140ef53e9c2d2259b014be42aff8cd',
     'The literal encoding name @import(sys-encoding) starts with nonletter @ and also contains forbidden parentheses.'),
    ('encoding06', '2ba8054a788d5ee079b88f858c869b8f749099a79dbbee1c2f307d0eb9087774',
     'The literal encoding name XYZ+999 contains forbidden +. The file comment saying WF does not make the declaration grammatical.'),
    ('encoding07', 'ad0beeab112de7b347cef8ddf39b89e4344d0ead58388817d81f0844f7640093',
     'The internal subset declares EMPTY root and external parsed GENERAL entity empty SYSTEM "dtd07.dtd"; &empty; occurs in root content. This is not an external subset or a parameter entity. The pinned companion begins literally <?xml version="1.0"?> followed by LF and a comment, in ASCII-compatible bytes with no BOM. Its present text declaration lacks the mandatory EncodingDecl of TextDecl [77]; an optional text declaration may be absent, but cannot omit encoding when present. The companion is not UTF-16 and is not a malformed EncName example. Inspection of this selected archive member is not resource resolution or proof that any parser reads it.'),
    ('utf16b', 'bd40ca00c2ff85b262e83d97a84a4435c23c355fb9ca497e202c1dfa12c3d4e6',
     'Original 98 bytes start FE FF and represent big-endian UTF-16.'),
    ('utf16l', '864ab6ec3989e7093598386111c536b0e2ed8c8b555c7c067950b0ba291cf81c',
     'Original 98 bytes start FF FE and represent little-endian UTF-16.'),
):
    utf16 = case_id.startswith('utf16')
    category = 'invalid' if utf16 else 'not-wf'
    uri = f'{category}/{case_id}.xml'
    attrs = {'URI': uri, 'ID': case_id, 'TYPE': category,
             'SECTIONS': '4.3.3 2.8' if utf16 else
                         '4.3.1 [77]' if case_id == 'encoding07' else '4.3.3 [81]',
             'ENTITIES': 'general' if case_id == 'encoding07' else 'none',
             'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}
    companions = []
    links = []
    if utf16:
        key = '23'
        rationale += (" Both decode to <?xml version='1.0' encoding='UTF-16'?>, LF, <root/>, LF. "
                      'The BOM agrees with the representation and declaration; UTF-16 is a legal EncName. '
                      'The XML declaration [23], EncodingDecl [80], EncName [81], empty-element tag [44] '
                      'and optional-doctype prolog [22] are satisfied. No DTD or root declaration is present: '
                      'catalog TYPE=invalid concerns validity, not ill-formed UTF-16 or malformed declaration syntax. '
                      'Section 2.8 requires a DTD for validity; undeclared root violates Element Valid VC. '
                      'Nonvalidating acceptance cannot prove validity, and absence of a doctype is not a [28] syntax violation.')
        links = [('production', k, 'production-satisfied') for k in ('80', '81', '44', '22')]
        links.append(('VC', 'elementvalid', 'constraint-violated'))
    elif case_id == 'encoding07':
        key = '77'
        companions = [{'Member': 'xmlconf/sun/not-wf/dtd07.dtd', 'Bytes': 222,
                       'Sha256': '8e0f750d1a67501dae4b1f184ca035785fabb68f1dcf685b00329ef88b6fc26c'}]
    else:
        key = '81'
        rationale += (' EncName [81] requires an initial ASCII letter followed only by letters, digits, '
                      'period, underscore or hyphen; thus the containing EncodingDecl [80] also fails. '
                      'These are declaration-spelling errors, not evidence of malformed encoded bytes, '
                      'BOM/declaration disagreement, or a syntactically legal but unsupported decoder name.')
        links = [('production', '80', 'production-violated')]
    rationale += (' Catalog has no OUTPUT selection; no historical output is invented. '
                  'Static original-byte relevance only; no parser execution, validation, diagnostic identity/order, '
                  'decoder support or resource-retrieval verdict.')
    CURATED_PRODUCTIONS[case_id] = {
        'Member': 'xmlconf/sun/' + uri, 'Catalog': f'xmlconf/sun/sun-{category}.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': companions, 'Kind': 'production', 'Key': key,
        'Expectation': 'production-satisfied' if utf16 else 'production-violated',
        'Rationale': rationale,
        'AdditionalRules': [
            {'Kind': kind, 'Key': rule, 'Expectation': expectation, 'Rationale': rationale}
            for kind, rule, expectation in links]
    }


# xml:space spelling is distinct from section 2.10 semantics and validity.
for case_id, member, catalog, attrs, sha, rationale in (
    ('rmt-e2e-57', 'xmlconf/eduni/errata-2e/E57.xml',
     'xmlconf/eduni/errata-2e/errata2e.xml',
     {'RECOMMENDATION': 'XML1.0-errata2e', 'SECTIONS': 'E57', 'URI': 'E57.xml',
      'ID': 'rmt-e2e-57', 'TYPE': 'error', 'ENTITIES': 'none', 'NAMESPACE': 'yes'},
     '728295f82bdc949f0ecad8d59074bdb46e47e3cdcbe40fe65fdd14db9c31d8db',
     'The original <foo xml:space="discard-all-but-the-first-three-spaces"/> has a legal [41] Attribute and quoted [10] AttValue. The unrecognized value is instead an error under section 2.10: processors MAY report it or recover by ignoring the attribute specification or reporting the erroneous value to the application. This is not a lexical violation, mandatory rejection, or an invented named WFC/VC. Catalog TYPE=error is preserved; no broad validity judgment is made.'),
    ('inv-required01', 'xmlconf/sun/invalid/required01.xml',
     'xmlconf/sun/sun-invalid.xml',
     {'URI': 'invalid/required01.xml', 'ID': 'inv-required01', 'SECTIONS': '3.1 2.10',
      'TYPE': 'invalid', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'},
     '073b94bdc2475d78efa1fcf208e948c754166247ea05ffad8bc4441bf9a0f8ee',
     'The internal subset declares root EMPTY but no attributes. The original xml:space=\'preserve\' satisfies [41] Attribute and [10] AttValue and uses a recognized section 2.10 value. Nonetheless xml:space is undeclared, violating VC Attribute Value Type (ValueType); reserved xml spelling does not supply a declaration. This is not an erroneous xml:space value, a missing #REQUIRED attribute, or a lexical failure. Nonvalidating acceptance cannot prove validity.'),
):
    rationale += (' Original catalog has no OUTPUT: historical output is null. '
                  'No required companions. Static original-byte relevance only; no parser execution, '
                  'diagnostic identity/order, validation, output comparison or retrieval credit.')
    CURATED_PRODUCTIONS[case_id] = {
        'Member': member, 'Catalog': catalog, 'CatalogAttributes': attrs,
        'Sha256': sha, 'Profile': 'XML10-ed5', 'RequiredCompanions': [],
        'Kind': 'production', 'Key': '41', 'Expectation': 'production-satisfied',
        'Rationale': rationale,
        'AdditionalRules': [
            {'Kind': 'production', 'Key': '10', 'Expectation': 'production-satisfied',
             'Rationale': rationale},
            *([{'Kind': 'VC', 'Key': 'ValueType', 'Expectation': 'constraint-violated',
                'Rationale': rationale}] if case_id == 'inv-required01' else [])]
    }


# Original errata-4e external-entity signatures; IDs are catalog selections, not filenames.
BOM_ENTITY_FIXTURES = [
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "invalid",
            "ENTITIES": "general",
            "ID": "invalid-bo-1",
            "URI": "inclbom_be.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0",
            "OUTPUT": "inclbom_out.xml"
        },
        "38b46b2e6d7acd59259e8b368ccb5588437bbf5c2848d2fc202eaa29ccc32945",
        "bom_be.xml",
        10,
        "60f92b6a69e061ea7d29edcd9ad69519ceeefafc3f1f0584bc2be13c24d2fe18"
    ],
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "invalid",
            "ENTITIES": "general",
            "ID": "invalid-bo-2",
            "URI": "inclbom_le.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0",
            "OUTPUT": "inclbom_out.xml"
        },
        "80621e0104caceedab6578509d0f405ee5de1d15a9a235bbc8c4e68ca9e8aa01",
        "bom_le.xml",
        10,
        "0730ba06a2666c94f0898609470ef876661bbbd561781e196057fb34049f0396"
    ],
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "invalid",
            "ENTITIES": "general",
            "ID": "invalid-bo-3",
            "URI": "incl8bom.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0",
            "OUTPUT": "inclbom_out.xml"
        },
        "72699e3c0429e974d84cc21c19045b82166944b31d1df15c01efa4f84c4265c5",
        "8bom.xml",
        7,
        "20925dd0f4149936111110de4fa4e7dc5c21027cf98bd4ffd8573c641a15fb75"
    ],
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "invalid",
            "ENTITIES": "general",
            "ID": "invalid-bo-4",
            "URI": "inclbombom_be.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0",
            "OUTPUT": "inclbombom_out.xml"
        },
        "1b1258436f73f581747f36debca113433968df482a393e76d8dbf382f47c834e",
        "bombom_be.xml",
        12,
        "3322af6489c8fe4b1b67c11914e40a4d4da3baeee41b8240626331f6755776d5"
    ],
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "invalid",
            "ENTITIES": "general",
            "ID": "invalid-bo-5",
            "URI": "inclbombom_le.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0",
            "OUTPUT": "inclbombom_out.xml"
        },
        "e4ff0493ec8d6be672695b419788e1b10e1b6d90d4b7e174ce6536fd7536c1d4",
        "bombom_le.xml",
        12,
        "6c1466425f90848b0fd90ae2f26d7bdc14ef6ae8e2bad1dbd070241dc891e059"
    ],
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "invalid",
            "ENTITIES": "general",
            "ID": "invalid-bo-6",
            "URI": "incl8bombom.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0",
            "OUTPUT": "inclbombom_out.xml"
        },
        "cfa49549af988eea65149753afb5f1688c641b724750c18efb6318fbc0fea678",
        "8bombom.xml",
        10,
        "da8d4757ee89738a00ed604539f6eec911cd99ced625178a27eedd207e08d58b"
    ],
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "error",
            "ENTITIES": "general",
            "ID": "invalid-bo-7",
            "URI": "inclbomboom_be.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0"
        },
        "bc7bbdf5ddae320f3a3ea2154a8d1ac95775aa8e96d87cf0eedcb05f26c7690a",
        "bomboom_be.xml",
        12,
        "4559d90b2392224ea7d45fd3e59b4dce0f750b551b21a727fb5a08fd3460fd93"
    ],
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "error",
            "ENTITIES": "general",
            "ID": "invalid-bo-8",
            "URI": "inclbomboom_le.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0"
        },
        "b5a325cd2e3fa787c606d8d99d84b1c523347767fd8729aafadbe7eb44dc0182",
        "bomboom_le.xml",
        12,
        "43706f3f7160deed9b16d0ddfa8e5cab3c19b400c5612b7c92f6f69afbaf6d74"
    ],
    [
        {
            "NAMESPACE": "yes",
            "RECOMMENDATION": "XML1.0-errata4e",
            "TYPE": "error",
            "ENTITIES": "general",
            "ID": "invalid-bo-9",
            "URI": "incl8bomboom.xml",
            "SECTIONS": "4.3.3",
            "VERSION": "1.0"
        },
        "06593c4784e98f3030c421f7e29742a7a84b30df8bbc2c8e57e6cb586570a44a",
        "8bomboom.xml",
        10,
        "5f0cfe96442d98ad3aa68e6b42e9b68c56bbba6d481f3c44957613fc619ddd14"
    ]
]
for attrs, sha, companion, size, companion_sha in BOM_ENTITY_FIXTURES:
    number = int(attrs['ID'].rsplit('-', 1)[1])
    rationale = (
        'Section 4.3.3 consumes the initial encoding signature, not character data. '
        + ('Only <f/> remains; no U+FEFF character remains. ' if number <= 3 else
           'The second mark is character U+FEFF, permitted by [2] Char, before <f/>. ' if number <= 6 else
           'After the signature, U+FFFE precedes <f/>: legal decoding but excluded by [2] Char. ')
        + 'This Char judgment is conditional on reading the external parsed entity; it is not a main-document Char violation or decoder failure. '
        'Section 4.4.3 requires validating inclusion. A nonvalidating processor MAY include the replacement text; if it does not, it MUST inform the application that it recognized, but did not read, the entity. '
        'The internal subset declares no elements: root is undeclared, and f is also undeclared if included, separately violating [39] Element Valid (elementvalid). '
        'No resolver permission, expansion observation, parser pass, diagnostic order, output comparison or execution credit is implied.'
    )
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/eduni/errata-4e/' + attrs['URI'],
        'Catalog': 'xmlconf/eduni/errata-4e/errata4e.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [{'Member': 'xmlconf/eduni/errata-4e/' + companion,
                                'Bytes': size, 'Sha256': companion_sha}],
        'Kind': 'production', 'Key': '2',
        'Expectation': 'production-violated' if number >= 7 else 'production-satisfied',
        'Rationale': rationale,
        'RecommendationLinks': [TARGETS['XML10-ed5'] + '#' + anchor
                                for anchor in ('charencoding', 'include-if-valid', 'elementvalid')],
        'AdditionalRules': [{'Kind': 'VC', 'Key': 'elementvalid',
                             'Expectation': 'constraint-violated', 'Rationale': rationale}]
    }


# #148 original-level relevance only; no parser/validator execution credit.
EDUNI_NAME_REMAINDER = [
    ({'NAMESPACE': 'yes', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0-errata4e', 'SECTIONS': '2.3', 'URI': '014a.xml', 'ID': 'x-rmt5-014a', 'TYPE': 'valid', 'EDITION': '5', 'VERSION': '1.0'}, '5d6e2f0efb977ac59ddfb5a94987e14e1e3879fa9e48d9e8f9717eb19a8da208', '5', 'production-satisfied', 'egg is element Name; eggſ is ID value, not markup Name syntax. U+017F legal in [4]/[4a]; local [5] satisfied. ID lexical validity is separate [56] obligation. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n02.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n02.xml'}, '6c008dd52924f36cbb12ac951e0f6300f52c9f5f79c6a849048c7c343f2257c6', '4', 'production-violated', 'U+0333 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Legal noninitial NameChar, not NameStartChar. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n03.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n03.xml'}, '806ae4ce1a51d4cd05bec17225ef8e2151a4c57d7f7f7616d40ee33e2a4f147d', '4', 'production-violated', 'U+0369 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Legal noninitial NameChar, not NameStartChar. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n04.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n04.xml'}, '8fa14a705c17d2779932435c74df6e7dddf7f1fbeb7649d260c1d9d48044a31c', '4', 'production-violated', 'U+037E occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n05.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n05.xml'}, 'a85e113dc5d8e34b0bda4990a8a53a2f0e6529ec067adc10a3d1a210b61eee8d', '4', 'production-violated', 'U+2000 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n06.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n06.xml'}, '4b519c703ad3c460184361eab6a93cdee416016e87a22c464f36d5662adc0a18', '4', 'production-violated', 'U+2001 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n07.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n07.xml'}, '849ca664ce063f3c636119eb66a4fab107cc13cedd02a4d06f14b34270e5d2d6', '4', 'production-violated', 'U+2002 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n08.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n08.xml'}, '9866e5f7ea1f4e2be2ff1fb690341dab768bab3e3fc6e39fe32f0d444fe81d0f', '4', 'production-violated', 'U+2005 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n09.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n09.xml'}, '8996395a0c40c119e7cb4d9d76a68540951a017163857de6533511b772943969', '4', 'production-violated', 'U+200B occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n10.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n10.xml'}, '838284c4c3affe2501501aa746b702f243634f9b5f65b1553bd39588c8b0e498', '4', 'production-violated', 'U+200E occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n11.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n11.xml'}, 'dc69cdfa9a2ec7804785dd9c2b7b3cf8260458c2516650d5d036fde36caba52b', '4', 'production-violated', 'U+200F occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n12.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n12.xml'}, 'a92c090402cb3b82afaa3807b53d550a1f520445222ef96641488aada7ddf616', '4', 'production-violated', 'U+2069 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n13.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n13.xml'}, '40a30e9e183cbe05ff152666a5eaff299214a4911044f8d0af304453da219526', '4', 'production-violated', 'U+2190 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n14.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n14.xml'}, 'ae0fa1bdc030d9ae865a93ed930faa9a718a8f3aa124c120cf15485d4ffd583c', '4', 'production-violated', 'U+23FF occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n15.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n15.xml'}, '78c938b6a6893804d6e68efe4d802b1c9feb44509a75b420e55defb80d44d11b', '4', 'production-violated', 'U+280F occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n16.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n16.xml'}, '75eb8d99d0821a421175fde4ae910a5e96b3d17f3914947b9864d2a56eff9468', '4', 'production-violated', 'U+2A00 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n17.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n17.xml'}, '947f38904f2f881f719fc15e8b93109d33ce507e26ff8f0a85fa0284319e7f72', '4', 'production-violated', 'U+2B00 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n18.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n18.xml'}, '27adffba212b8130e46ac29df762c1769e1f35247e5cd761f16694cc9a70868b', '4', 'production-violated', 'U+2BFF occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n19.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n19.xml'}, '12565536105d86614910ae251e25b042cfb8620441791cfef5120a373a209008', '4', 'production-violated', 'U+2FFF occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n20.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n20.xml'}, '214481f0aa367d669c7cadd5ce2e398adbaa5f0cf9fdf42f54739408921d384e', '4', 'production-violated', 'U+3000 occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n21.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n21.xml'}, '850385383bb1851de6b162666fe05c6041ef7928c1b875004eeb19caf7fa2a84', '4', 'encoding-fatal-before-grammar', 'Original bytes ED A0 80 attempt surrogate code point U+D800, not a valid Unicode scalar. With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error before grammar. [4] NameStartChar is contextual only; no decoded surrogate scalar exists for grammar assessment. No parser/validator execution or whole-document validity credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n22.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n22.xml'}, '3524e990915522988d5ccb12ebed62436b597c08dec201431b544e6b14fe75c9', '4', 'encoding-fatal-before-grammar', 'Original bytes ED A0 81 attempt surrogate code point U+D801, not a valid Unicode scalar. With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error before grammar. [4] NameStartChar is contextual only; no decoded surrogate scalar exists for grammar assessment. No parser/validator execution or whole-document validity credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n23.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n23.xml'}, 'f0d46c18cca3e0a86d12d3b120dacdb1d17efa23c26bf36691095bdc4dab06ed', '4', 'encoding-fatal-before-grammar', 'Original bytes ED AB BF attempt surrogate code point U+DAFF, not a valid Unicode scalar. With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error before grammar. [4] NameStartChar is contextual only; no decoded surrogate scalar exists for grammar assessment. No parser/validator execution or whole-document validity credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n24.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n24.xml'}, '671f56e755e78531a2f903ec85a9692beadca10b1a61629a55d0ade8b99c7dcd', '4', 'encoding-fatal-before-grammar', 'Original bytes ED BF BF attempt surrogate code point U+DFFF, not a valid Unicode scalar. With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error before grammar. [4] NameStartChar is contextual only; no decoded surrogate scalar exists for grammar assessment. No parser/validator execution or whole-document validity credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n25.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n25.xml'}, '8e7c38073c13cc16b9dbe6b59db63e87f716059b514a77250b07478928f20969', '4', 'production-violated', 'U+EFFF occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n26.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n26.xml'}, '47d3f0f8eeed5785c6137e665f499b21a6bb5641bf2c8bb7cf492d459c1970fd', '4', 'production-violated', 'U+F1FF occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n27.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n27.xml'}, '27a120a49b76bd8f4c92eeb2e7e3a907fe02c2baaf69d4a9682d7467cb279d08', '4', 'production-violated', 'U+F8FF occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04n28.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04-ibm04n28.xml'}, 'f68a8cd6393c4f6b93911db2e583b705d26d5cdc3b6854d537027c938f8a7ef0', '4', 'production-violated', 'U+FFFF occurs initially in DOCTYPE, element declaration and empty-element Names. Excluded by [4] NameStartChar; [5] fails. Actual U+FFFF, not comment FFFFF; [2] Char also excludes it. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an01.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an01.xml'}, '6de3ad9484d24d21e677ee1ea5f03af59618717d114ff089f269f1069b1b7d89', '4a', 'production-violated', 'U+00B8 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an02.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an02.xml'}, 'c597e91d42937d172a617679c04765f0f8d186d17964d5ee802d5d7a77de7420', '4a', 'production-violated', 'U+00A1 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an03.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an03.xml'}, '1b512e43402ba2aa7e90fa48a1b1d1870bbcc1f3f99d4163b3d04a31713b60b7', '4a', 'production-violated', 'U+00AF occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an04.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an04.xml'}, 'ad9007fdf7d85773fd039e2cca23cf4f58d66ae4433794d801b1093c5ded126d', '4a', 'production-violated', 'U+037E occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an05.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an05.xml'}, '034b1e7fffb0e10074bdabc1f39684d17cf2bbf902d10171ad84b6192ca47355', '4a', 'production-violated', 'U+2000 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an06.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an06.xml'}, 'eff33158e5a4b3dd93edd2cac744e42a4f67fa8d09eaf0246e1be7b7b36bd862', '4a', 'production-violated', 'U+2001 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an07.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an07.xml'}, '92082aa31efb218548791f026cf2d863cc016653d24d868ba167ada8a74970c6', '4a', 'production-violated', 'U+2002 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an08.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an08.xml'}, '382a91f5f48a86a8cae4c2e1e3aaaa4c7a2fd2d524a766aa020f80f4428b0212', '4a', 'production-violated', 'U+2005 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an09.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an09.xml'}, 'f6231ec562a768d2ece0549842bf3c3fb400b3655c0a3af3a1a1008cae21b069', '4a', 'production-violated', 'U+200B occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an10.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an10.xml'}, '09ac43834d4b38cfe79ec3230409b91e949842a5a957fa7955959dffb2c0a02a', '4a', 'production-violated', 'U+200E occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an11.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an11.xml'}, '8fca336678193efc42b16358045089e39139bb2d3ec0df43e7cd9038691e5a40', '4a', 'production-violated', 'U+203D occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Actual U+203D contradicts comment 2038. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an12.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an12.xml'}, '0b34ec732d7113f6910c10debf906f68a8f577ac71e20e5b01d5a348087e4ff8', '4a', 'production-violated', 'U+2041 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an13.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an13.xml'}, 'b0a851d1dfecbd4a588f15f3062373dafdba5044e71ef68d6b38eb03e6583c88', '4a', 'production-violated', 'U+2190 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an14.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an14.xml'}, '41137ff3b8a2c4f66736f3c560d70fc4e321bf776d8baf6f1f42e8201b3795b1', '4a', 'production-violated', 'U+23FF occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an15.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an15.xml'}, '1ebd85c2cb7567e46314b18d829e832fe60bba69e6c5eace62e5a19720bdfcc2', '4a', 'production-violated', 'U+280F occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an16.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an16.xml'}, 'd0e45b79c0d90019f134c9723f6a33beefef833eca24992c22d2c60d2407028b', '4a', 'production-violated', 'U+2A00 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an17.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an17.xml'}, '888ef44cc37c96b7196930b1f3c8b02f1cebf88bd05701bd344de00acf11e702', '4a', 'production-violated', 'U+FDD0 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an18.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an18.xml'}, '775993b52a430fc43592523391de8ba6af95b26a8454d1a234c61e7e2653c459', '4a', 'production-violated', 'U+FDEF occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an19.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an19.xml'}, 'ac0a06d3c46ee8b3d790482ce6e08a38f8c40966b05a9e7159717f12555ba55d', '4a', 'production-violated', 'U+2FFF occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an20.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an20.xml'}, 'f953a9592491937cc6924ea82f237e285e4114b553e7f0b9d4f722a6e4da4029', '4a', 'production-violated', 'U+3000 occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an21.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an21.xml'}, 'ba471fa2c3581814cd73cef0dcd5815f5cbbd50cacdbf9648f73b648516575e4', '4a', 'encoding-fatal-before-grammar', 'Original bytes ED A0 80 attempt surrogate code point U+D800, not a valid Unicode scalar. With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error before grammar. [4a] NameChar is contextual only; no decoded surrogate scalar exists for grammar assessment. No parser/validator execution or whole-document validity credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an22.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an22.xml'}, '0284f2155e6542fa2aa7800ffa18e9e0d548d60b71249561bebe1305ff896143', '4a', 'encoding-fatal-before-grammar', 'Original bytes ED A0 81 attempt surrogate code point U+D801, not a valid Unicode scalar. With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error before grammar. [4a] NameChar is contextual only; no decoded surrogate scalar exists for grammar assessment. No parser/validator execution or whole-document validity credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an23.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an23.xml'}, '69216cd2bab332c34d1eef7b3664ecb729c071568fe759190b4bd312fa4103ac', '4a', 'encoding-fatal-before-grammar', 'Original bytes ED AB BF attempt surrogate code point U+DAFF, not a valid Unicode scalar. With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error before grammar. [4a] NameChar is contextual only; no decoded surrogate scalar exists for grammar assessment. No parser/validator execution or whole-document validity credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an24.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an24.xml'}, '2e2642c39a5a9218870dbeb105fea529a496dbd4d36fda5c4cb8b9734caf424e', '4a', 'encoding-fatal-before-grammar', 'Original bytes ED BF BF attempt surrogate code point U+DFFF, not a valid Unicode scalar. With no encoding declaration or BOM, section 4.3.3 requires UTF-8 and makes these ill-formed code units a fatal error before grammar. [4a] NameChar is contextual only; no decoded surrogate scalar exists for grammar assessment. No parser/validator execution or whole-document validity credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an25.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an25.xml'}, 'b8515ce4845c9669b311cdb63fa5d23572034c7b98f70ab9feec6488a46b27fe', '4a', 'production-violated', 'U+EFFF occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an26.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an26.xml'}, '83eadfd6ea070e91d8643218dadd03e1841df8ccefb233e9dce6f804c7bb0b28', '4a', 'production-violated', 'U+F1FF occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an27.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an27.xml'}, '4fcf88ac9946d06280f7bb954ba17a57cf67ef3414bedce6877b93e6b0de5919', '4a', 'production-violated', 'U+F8FF occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm04an28.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P04a-ibm04an28.xml'}, '5ee7844bf2c885026a0da86b46bb0419f9d471096e99ac883650ab1fb8ef0589', '4a', 'production-violated', 'U+FFFF occurs after IllegalNameChar in DOCTYPE, element declaration and empty-element Names. Excluded by [4a] NameChar; [5] fails. Actual U+FFFF, not comment FFFFF; [2] Char also excludes it. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm05n01.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P05-ibm05n01.xml'}, '47fdb9ee2bc8e9b82ca643e9d0f49cc6beb6cf1b353d08fa1c6351656ff0a0f5', '5', 'production-violated', 'U+000B in child declaration and empty-element Name. U+000B excluded by [2] Char and [4a], even noninitially. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm05n02.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P05-ibm05n02.xml'}, '18d9c1580d6a834e482a1fcc7760fb87714aa27d4ab6bacbadf3e29ed565a316', '5', 'production-violated', 'U+0300 in child declaration and empty-element Name. Initial character is legal NameChar but not NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm05n03.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P05-ibm05n03.xml'}, 'ca543481bd233e3892f1474a408af8a42c55639dce02a9cc353b570c0f1b4a8b', '5', 'production-violated', 'U+036F in child declaration and empty-element Name. Initial character is legal NameChar but not NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm05n04.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P05-ibm05n04.xml'}, '4dcd50c25ce0d4e4fb4ccc16a2cbad3b96b585007a5be9660ca99808b7db6e78', '5', 'production-violated', 'U+203F in child declaration and empty-element Name. Initial character is legal NameChar but not NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm05n05.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P05-ibm05n05.xml'}, '16e49a7f4a154b7cf8bc12f4e1e2babfbd1331ada518b079dd0f5c58a582d73f', '5', 'production-violated', 'U+2040 in child declaration and empty-element Name. Initial character is legal NameChar but not NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm05n06.xml', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-not-wf-P05-ibm05n06.xml'}, '44ac94dfaddd7daa14b24ccae778fd2f447a22313e7cd4b651e81707bb3c2448', '5', 'production-violated', 'U+00B7 in child declaration and empty-element Name. Initial character is legal NameChar but not NameStartChar; [5] fails. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm05v04.xml', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-valid-P05-ibm05v04.xml'}, 'e1028120824e42144aad68fe973e1a828bf9c741848e176e842a4cf1f0d47ccc', '5', 'production-satisfied', 'ASCII markup Names satisfy [5]. The <LegalName> start tag includes its closing >; the apparent attr assignments that follow are character data, not attributes. ID/IDREF declarations on LegalName0..47 do not type this text. No missing > well-formedness defect or ID/IDREF lexical-validity credit is established. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
    ({'VERSION': '1.0', 'EDITION': '5', 'RECOMMENDATION': 'XML1.0-errata4e', 'URI': 'ibm07v01.xml', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ENTITIES': 'none', 'SECTIONS': '2.3', 'ID': 'x-ibm-1-0.5-valid-P047-ibm07v01.xml'}, '7d368596fa8b1becbc25b12834375a8334faa93d7f6a2e99c3d8ea189c1b0896', '7', 'production-satisfied', 'thistoken0..37 values are NMTOKENs, not markup Names: colon, period, digit and middle dot need not be NameStartChar. Actual values satisfy [7] via [4a]; stale comment lists absent characters. Tokenized-attribute validity is separate. Local grammar only; no whole-document validity or execution credit. No external companions or selected OUTPUT.'),
]
for attrs, sha, key, expectation, rationale in EDUNI_NAME_REMAINDER:
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/eduni/errata-4e/' + attrs['URI'],
        'Catalog': 'xmlconf/eduni/errata-4e/errata4e.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'Kind': 'production', 'Key': key, 'Expectation': expectation,
        'Rationale': rationale, 'RequiredCompanions': [],
        'RecommendationLinks': [TARGETS['XML10-ed5'] + '#' + anchor for anchor in
                                ('NT-NameStartChar', 'NT-NameChar', 'NT-Name', 'NT-Nmtoken', 'NT-Char')] +
                               ([TARGETS['XML10-ed5'] + '#charencoding']
                                if expectation == 'encoding-fatal-before-grammar' else [])
    }

# Deferred narrow migration: test_rule_index.py's explicit 047/048 absence
# control predates these original-level relevance pins; retain other exclusions.
# NE13c DiagnosticOracle and ht047/048 source/event-copy evidence stay separate.
NS_RESERVED_REMAINDER = [
    ({'RECOMMENDATION': 'NS1.0', 'SECTIONS': 'NE03', 'URI': '047.xml', 'ID': 'ht-ns10-047', 'TYPE': 'valid'}, 'xmlconf/eduni/namespaces/1.0/047.xml', 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml', '9a4ca77085652c81087d1b05b279d23aa68e75e92b38cee53b458a717567d119', 'constraint-satisfied', 'xml:foo element/root declaration uses predefined xml binding without declaration. Section 3 xmlReserved relevance only, no parser/validator or diagnostic-order credit. No external companions or selected OUTPUT.'),
    ({'RECOMMENDATION': 'NS1.0', 'SECTIONS': 'NE03', 'URI': '048.xml', 'ID': 'ht-ns10-048', 'TYPE': 'valid'}, 'xmlconf/eduni/namespaces/1.0/048.xml', 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml', '6f5ef7f5b2dcf696d84749898c3e523cfd4f9e96fc8a1d95a73022ae56dd2986', 'constraint-satisfied', 'xml:foo CDATA attribute on x uses predefined xml binding; empty value legal. Section 3 xmlReserved relevance only, no parser/validator or diagnostic-order credit. No external companions or selected OUTPUT.'),
    ({'RECOMMENDATION': 'NS1.0-errata1e', 'SECTIONS': 'NE13', 'URI': 'NE13a.xml', 'ID': 'rmt-ns-e1.0-13a', 'TYPE': 'not-wf'}, 'xmlconf/eduni/namespaces/errata-1e/NE13a.xml', 'xmlconf/eduni/namespaces/errata-1e/errata1e.xml', '394290e0c188b96b7e2e833e0a274b4e96afa5b5d534c8c1d6da9ca8e8624fd8', 'constraint-violated', 'Default namespace is XML URI, expressly forbidden. Section 3 xmlReserved relevance only, no parser/validator or diagnostic-order credit. No external companions or selected OUTPUT.'),
    ({'RECOMMENDATION': 'NS1.0-errata1e', 'SECTIONS': 'NE13', 'URI': 'NE13b.xml', 'ID': 'rmt-ns-e1.0-13b', 'TYPE': 'not-wf'}, 'xmlconf/eduni/namespaces/errata-1e/NE13b.xml', 'xmlconf/eduni/namespaces/errata-1e/errata1e.xml', '4e1eb0b42efb1721340ff5e857012a1caded47503914a03769ed621345cdb3aa', 'constraint-violated', 'Default namespace is xmlns URI, expressly forbidden. Section 3 xmlReserved relevance only, no parser/validator or diagnostic-order credit. No external companions or selected OUTPUT.'),
    ({'RECOMMENDATION': 'NS1.0-errata1e', 'SECTIONS': 'NE13', 'URI': 'NE13c.xml', 'ID': 'rmt-ns-e1.0-13c', 'TYPE': 'not-wf'}, 'xmlconf/eduni/namespaces/errata-1e/NE13c.xml', 'xmlconf/eduni/namespaces/errata-1e/errata1e.xml', '16569bc38e866ff0c49d7c8534efac7193ff5f85dc7b0b4fde7663db8d73bcaa', 'constraint-violated', 'Actual element xmlns:foo uses forbidden xmlns prefix. DOCTYPE foo mismatch is separate validity-only issue. Section 3 xmlReserved relevance only, no parser/validator or diagnostic-order credit. No external companions or selected OUTPUT.'),
]
for attrs, member, catalog, sha, expectation, rationale in NS_RESERVED_REMAINDER:
    CURATED_NAMED[attrs['ID']] = {
        'Member': member, 'Catalog': catalog, 'CatalogAttributes': attrs,
        'Sha256': sha, 'Profile': 'NS10-ed3', 'Kind': 'NSC', 'Key': 'xmlReserved',
        'Expectation': expectation, 'Rationale': rationale, 'RequiredCompanions': [],
        'RecommendationLinks': [TARGETS['NS10-ed3'] + '#xmlReserved']
    }





# #148: static original OASIS document-family adjudication against pinned XML5 REC.
# 99 default-applicable unpinned rows: 61 not-wf, 30 invalid, 8 valid.
# Sections 2.1..2.9: 5/1/28/5/4/6/4/39/7. Unresolved: none.
for attrs, sha in (
    ({"TYPE":"valid","SECTIONS":"2.2 [1]","ID":"o-p01pass2","URI":"p01pass2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "2c4628731ce3ec75460742ecedc804ad6dc809adbfd2d26f1d0e7b6e539f7645"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "1",
        'Expectation': "production-satisfied",
        'Rationale': "One root and legal optional prolog/trailing Misc satisfy document. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"valid","SECTIONS":"2.3 [7]","ID":"o-p07pass1","URI":"p07pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "f273a5ef205c0974d2b785c654699c34694f7770b33f29dcacd01872e3d5e8e9"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "7",
        'Expectation': "production-satisfied",
        'Rationale': "Enumeration tokens including 0, -a, :a and . are nonempty NameChar sequences; these are Nmtokens, not markup Names. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"valid","SECTIONS":"2.3 [12]","ID":"o-p12pass1","URI":"p12pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "296afbc69dbc80d1d8446ae11dfd07f3b04b92af8c00fabd61598ef073e24fb0"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "12",
        'Expectation': "production-satisfied",
        'Rationale': "Public identifiers use permitted PubidChar with matching quotes; apostrophe occurs only within double quotes. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"valid","SECTIONS":"2.8 [22]","ID":"o-p22pass4","URI":"p22pass4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "78c9de27670b72c57d62b208808576c5140f1ecbc3d09ac61cb17f37d21db083"),
    ({"TYPE":"valid","SECTIONS":"2.8 [22]","ID":"o-p22pass5","URI":"p22pass5.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "f921c3370238da9a38257819cfd21292d155c9517b72fafcd366844eadb63e61"),
    ({"TYPE":"valid","SECTIONS":"2.8 [22]","ID":"o-p22pass6","URI":"p22pass6.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "67724a6eb14ef2495f29ac093e8e336de7f08a82d26d34c4d6df1385e3e7aba2"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "22",
        'Expectation': "production-satisfied",
        'Rationale': "Optional XMLDecl, Misc and optional doctypedecl occur in prolog order; separating whitespace between complete declarations is optional. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"valid","SECTIONS":"2.8 [29]","ID":"o-p29pass1","URI":"p29pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "7c279fff12a27e66ce05df6c2c4fe6c6c2191f9e5c719b1ef28028c6a98378b8"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "29",
        'Expectation': "production-satisfied",
        'Rationale': "Legal element, attribute-list, internal parameter entity and notation declarations, comments and PIs satisfy markupdecl. Empty parameter entity is unused and has no external dependency. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"valid","SECTIONS":"2.4 2.5 2.6 2.7 [15] [16] [18]","ID":"o-p43pass1","URI":"p43pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "a14407d58b1c2ed01448e7444a307ff6b6936e329165d227a40e569893ab2d71"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "43",
        'Expectation': "production-satisfied",
        'Rationale': "CharData, comments, PIs and two CDATA sections are locally legal. Internal ent replacement has balanced elem content; markup-looking CDATA text and references remain literal. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"production","Key":"14","Expectation":"production-satisfied","Rationale":"CharData, comments, PIs and two CDATA sections are locally legal. Internal ent replacement has balanced elem content; markup-looking CDATA text and references remain literal."},{"Kind":"production","Key":"15","Expectation":"production-satisfied","Rationale":"CharData, comments, PIs and two CDATA sections are locally legal. Internal ent replacement has balanced elem content; markup-looking CDATA text and references remain literal."},{"Kind":"production","Key":"16","Expectation":"production-satisfied","Rationale":"CharData, comments, PIs and two CDATA sections are locally legal. Internal ent replacement has balanced elem content; markup-looking CDATA text and references remain literal."},{"Kind":"production","Key":"18","Expectation":"production-satisfied","Rationale":"CharData, comments, PIs and two CDATA sections are locally legal. Internal ent replacement has balanced elem content; markup-looking CDATA text and references remain literal."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.1 [1]","ID":"o-p01pass3","URI":"p01pass3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "56cdebf54906b5f1ed19028c118e730f32d927069715174b9e9a91478b7021f6"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "1",
        'Expectation': "production-satisfied",
        'Rationale': "One root and legal optional prolog/trailing Misc satisfy document. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.3 [8]","ID":"o-p08fail1","URI":"p08fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "1109ee86b5a0766b850842566d6714b72fc72bd785526fe45440c4cbfb8c3244"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "8",
        'Expectation': "production-violated", 'RequiresValidation': True,
        'Rationale': "Empty NMTOKENS value fails nonempty Nmtokens. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"nmtok","Expectation":"constraint-violated","Rationale":"NMTOKENS values must match Nmtokens after normalization; quoted AttValue is locally legal."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.3 [8]","ID":"o-p08fail2","URI":"p08fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "0ec3e3359277a2ddfb9751686db306a494d7dc7f92707024982c21456b751f71"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "8",
        'Expectation': "production-violated", 'RequiresValidation': True,
        'Rationale': "Slash in abc / def is not NameChar; normalized NMTOKENS value fails Nmtokens. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"nmtok","Expectation":"constraint-violated","Rationale":"NMTOKENS values must match Nmtokens after normalization; quoted AttValue is locally legal."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.3 [10]","ID":"o-p10pass1","URI":"p10pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "3d91274e7623ef99e3db172bbe032fa990862c86674c007dde8a37b2c5b56aeb"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "10",
        'Expectation': "production-satisfied",
        'Rationale': "Matching attribute quotes permit opposite quotes, greater-than, percent and references; reference-produced quotes do not terminate literals. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.4 [14]","ID":"o-p14pass1","URI":"p14pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "e71bee4a9a4d2c41b42c74c28c2aac69675cb5b2fbaa18a168d18c4231bd665c"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "14",
        'Expectation': "production-satisfied",
        'Rationale': "Percent and ]] are legal CharData; escaped less-than and ampersand are references. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.5 [15]","ID":"o-p15pass1","URI":"p15pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "9ebd5f465a4775e67c70c5db6f16ea6bdb9cbbf55456a59dda515607cbfd9d0c"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "15",
        'Expectation': "production-satisfied",
        'Rationale': "Comments contain isolated hyphens and markup-looking text but no double hyphen. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.6 [16] [17]","ID":"o-p16pass1","URI":"p16pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "ffe85655856d4f8e6406bc0ab4d8c529f099ef543448c306f8b7ba393c800cf5"),
    ({"TYPE":"invalid","SECTIONS":"2.6 [16]","ID":"o-p16pass2","URI":"p16pass2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "6270a77da0e16dd0b22bdda710d52f3b98aadd2204bd3d6d1004ae9a581b7260"),
    ({"TYPE":"invalid","SECTIONS":"2.6 [16]","ID":"o-p16pass3","URI":"p16pass3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "271148d0e613e1b95a8d45ddf9633ac1a70319b6878faf14f078ee8c2687d546"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "16",
        'Expectation': "production-satisfied",
        'Rationale': "Legal targets (xmla is not reserved xml), optional S-separated data and exact ?> satisfy PI. Quotes and markup-like data have no attribute/entity role. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.7 [18]","ID":"o-p18pass1","URI":"p18pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "a7610ebcef1fad9dc017c02fcf4cbb1459fc410bc33eb282672054c4bb716ce8"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "18",
        'Expectation': "production-satisfied",
        'Rationale': "Exact CDATA sections terminate at first ]]>; apparent nested openers and references are literal data. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.8 [22]","ID":"o-p22pass1","URI":"p22pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "4dc339382cd23d67f5ce34752b506eb057bde1f7ef112444ad2c11d8bd33e17f"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [22]","ID":"o-p22pass2","URI":"p22pass2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "7e74f4e927b27cedbef2f6ad7d410a47b96aa3fcee842cdb7da3bc01d9cd8f1f"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [22]","ID":"o-p22pass3","URI":"p22pass3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "20054bc7c7dfd68e665e16a8b45da1cb7524495c96a962507f74389631bcda86"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "22",
        'Expectation': "production-satisfied",
        'Rationale': "Optional XMLDecl, Misc and optional doctypedecl occur in prolog order; separating whitespace between complete declarations is optional. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.8 [23]","ID":"o-p23pass1","URI":"p23pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "7e74f4e927b27cedbef2f6ad7d410a47b96aa3fcee842cdb7da3bc01d9cd8f1f"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [23]","ID":"o-p23pass2","URI":"p23pass2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "d6595ee3355717f445f14641a6e69053e6ca8b0a5f07b1b14c2c2dd29a2acf0c"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [23]","ID":"o-p23pass3","URI":"p23pass3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "32cb78830a8c2cb8c3224f2dfa1507f800e626fb3fcdfee5080af1b368492862"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [23]","ID":"o-p23pass4","URI":"p23pass4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "8a2f95cd8c309c5848dab26c4bdadaab2e654900be5d8d6808066ebb0336f611"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "23",
        'Expectation': "production-satisfied",
        'Rationale': "Required VersionInfo, optional EncodingDecl before SDDecl and exact ?> satisfy XMLDecl. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.8 [24]","ID":"o-p24pass1","URI":"p24pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "7e74f4e927b27cedbef2f6ad7d410a47b96aa3fcee842cdb7da3bc01d9cd8f1f"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [24]","ID":"o-p24pass2","URI":"p24pass2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "2af6f04f2f9884b2095ffb3ac59634a2415880e16514d3353fda659c27b5dafd"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [24]","ID":"o-p24pass3","URI":"p24pass3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "52e56607e0609205be8be4aee07eddd2e1793af41f2d214ff6dc5ba8a484ffb1"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [24]","ID":"o-p24pass4","URI":"p24pass4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "aed31e1117c6ddaeec3c55ee1f4c2c26083066f7e89042567dfc985535f161bf"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "24",
        'Expectation': "production-satisfied",
        'Rationale': "VersionInfo has leading S, version, Eq and matching quotes around 1.0; whitespace around equals is permitted. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.8 [25]","ID":"o-p25pass1","URI":"p25pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "7e74f4e927b27cedbef2f6ad7d410a47b96aa3fcee842cdb7da3bc01d9cd8f1f"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [25]","ID":"o-p25pass2","URI":"p25pass2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "515bbaca69b4c03eaa7cb7a04830aa1f95c8da80fb5b93f7b7c459c49f1bc4c9"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "25",
        'Expectation': "production-satisfied",
        'Rationale': "Eq permits optional S on either side of equals. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.8 [26]","ID":"o-p26pass1","URI":"p26pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "935b1cb2cfe3cef22e354c92de4cd1e7ee56efde2b277f1c71e1dc1758c6b007"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "26",
        'Expectation': "production-satisfied",
        'Rationale': "1.0 satisfies Fifth Edition VersionNum: 1. followed by one or more digits. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.8 [27]","ID":"o-p27pass1","URI":"p27pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "8c7505635d7a2ad9efde927f705a8e554bf685048b25aa13f9a202c8e8a86abf"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [27]","ID":"o-p27pass2","URI":"p27pass2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "7e4841fd9842519cf3202810f6e2870aa6645afc392a14d3370866bc8c7808b3"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [27]","ID":"o-p27pass3","URI":"p27pass3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "1e3ba735217d4e74e513b4a2bff3c6bd087db649a8df10e70ea932978d28514a"),
    ({"TYPE":"invalid","SECTIONS":"2.8 [27]","ID":"o-p27pass4","URI":"p27pass4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "3ba2f1344d2150bbbedb4298bc67eb95c1f7de6e7f119b1d50bbb3b6a1ccf740"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "27",
        'Expectation': "production-satisfied",
        'Rationale': "Comments, PIs and whitespace each supply Misc; surrounding repetition permits successive items. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"invalid","SECTIONS":"2.9 [32]","ID":"o-p32pass1","URI":"p32pass1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "32cb78830a8c2cb8c3224f2dfa1507f800e626fb3fcdfee5080af1b368492862"),
    ({"TYPE":"invalid","SECTIONS":"2.9 [32]","ID":"o-p32pass2","URI":"p32pass2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "532970317b705de033a7b37dbb02aae4e9a9aa9d120b812a8fe4f6d4c39e1ea4"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "32",
        'Expectation': "production-satisfied",
        'Rationale': "Leading S, standalone, Eq and matching quotes around lowercase yes/no satisfy SDDecl. No external declarations exist, so standalone has no semantic effect. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"VC","Key":"elementvalid","Expectation":"constraint-violated","Rationale":"No DTD or element declaration exists; the actual root is undeclared. This validity defect does not negate locally satisfied grammar."}]
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.1 [1]","ID":"o-p01fail1","URI":"p01fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "0c731166ba9e7e879845b53c4ffcbe1f52134320c9e1676fa29bdac7dc9ea9c0"),
    ({"TYPE":"not-wf","SECTIONS":"2.1 [1]","ID":"o-p01fail2","URI":"p01fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "beda56d0cc56712dc52512ddd4c511ba4fa086ebf7058e51aca5aa17daf857bc"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "1",
        'Expectation': "production-violated",
        'Rationale': "XMLDecl after whitespace/comment violates prolog order; its local spelling is legal. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"production","Key":"23","Expectation":"production-satisfied","Rationale":"Local XMLDecl spelling is legal; enclosing prolog placement is not."}]
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.1 [1]","ID":"o-p01fail3","URI":"p01fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "ed3c6b6da9d807acad4fa934d2cf26931a22a2faa4d7ebc4f4ed016b2081d353"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "1",
        'Expectation': "production-violated",
        'Rationale': "Two top-level elements violate the single-element document grammar. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.1 [1]","ID":"o-p01fail4","URI":"p01fail4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "c44264ea3512798fadb6f2ab60eacdff26181b0842b88ade560fa62ad271ec45"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "1",
        'Expectation': "production-violated",
        'Rationale': "Unclosed doc element cannot supply document. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [4]","ID":"o-p04fail1","URI":"p04fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "732b1032e071aa111e172c3a87f5f81597e5afb74b659ca8f7fcb434b072279d"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "5",
        'Expectation': "production-violated",
        'Rationale': "Noninitial @ is excluded by Fifth Edition NameChar; element Name fails (historical [4] is not Fifth Edition numbering). Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [4]","ID":"o-p04fail2","URI":"p04fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "b0ec75d8c08f4d36685d8b96cc570f985e8e7e8aa2024218bc30b2f6b711edbe"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "5",
        'Expectation': "production-violated",
        'Rationale': "Noninitial # is excluded by Fifth Edition NameChar; element Name fails (historical [4] is not Fifth Edition numbering). Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [4]","ID":"o-p04fail3","URI":"p04fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "3e45352ed06487ee198894a2ec53474283e14966158cfd223e35b2b38c033b6b"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "5",
        'Expectation': "production-violated",
        'Rationale': "Noninitial $ is excluded by Fifth Edition NameChar; element Name fails (historical [4] is not Fifth Edition numbering). Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [5]","ID":"o-p05fail1","URI":"p05fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "3a038537cab331e525ce387407773cba622740c7871eb57c72e586b9680dd0fe"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "5",
        'Expectation': "production-violated",
        'Rationale': "Initial digit zero is NameChar but not NameStartChar; Name fails. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [5]","ID":"o-p05fail2","URI":"p05fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "458be354e90fdc8687b5327f3c28141bab37cb03d942342b7692f26d538b9acc"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "5",
        'Expectation': "production-violated",
        'Rationale': "Initial period is NameChar but not NameStartChar; Name fails. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [5]","ID":"o-p05fail3","URI":"p05fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "2b739bc018c00927e9f7568fdf4d38024b8ebe14ab4ade16d9f94cb92d634db5"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "5",
        'Expectation': "production-violated",
        'Rationale': "Initial hyphen is NameChar but not NameStartChar; Name fails. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [5]","ID":"o-p05fail4","URI":"p05fail4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "8601db2868e39f5f47b53e7a63de3c08034097232eff905ee980e87674999676"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "5",
        'Expectation': "production-violated",
        'Rationale': "Initial U+0300 is NameChar but not NameStartChar; Name fails. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [5]","ID":"o-p05fail5","URI":"p05fail5.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "245c23617d65c9dfd4a89881a19394bda93c37e46d9649299ca5c89e57b378b4"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "5",
        'Expectation': "production-violated",
        'Rationale': "Initial U+00B7 is NameChar but not NameStartChar; Name fails. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [9]","ID":"o-p09fail3","URI":"p09fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "ebf4bffef077a6943640e4970393d031f3c888dc256096265413142821ea4805"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "9",
        'Expectation': "production-violated",
        'Rationale': "EntityValue has numeric reference missing its semicolon; bare ampersand cannot match Reference. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [9]","ID":"o-p09fail4","URI":"p09fail4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "31b6a4261ef31ca22381f1cfc910e30a14fc1f118b35a27bcf3954df0b9640d5"),
    ({"TYPE":"not-wf","SECTIONS":"2.3 [9]","ID":"o-p09fail5","URI":"p09fail5.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "2d1c55ac1b3a4d8a90048e348f33b6bc7151505b7812c6e47db963a79742b455"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "9",
        'Expectation': "production-violated",
        'Rationale': "EntityValue quote delimiters do not match. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [10]","ID":"o-p10fail1","URI":"p10fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "15bc101c84308fe48d90f23faa6161447e9cf9d1f39eaf47732cbf791083f454"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "10",
        'Expectation': "production-violated",
        'Rationale': "Literal less-than is forbidden in AttValue. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [10]","ID":"o-p10fail2","URI":"p10fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "f3f8c5b20355226503fb60e16f35ae49ccf43e1635e2bc8a5270bcd51b5db360"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "10",
        'Expectation': "production-violated",
        'Rationale': "Bare ampersand is not a complete Reference. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [10]","ID":"o-p10fail3","URI":"p10fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "8d667afe0d32db43be873c031c9750fba802d90cda2889c93f0f9efd670c58db"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "10",
        'Expectation': "production-violated",
        'Rationale': "Attribute quote delimiters do not match. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [11]","ID":"o-p11fail1","URI":"p11fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "50e68cb77c9efbf23a16205faa6c09d6be7ca485cf09b36df91a63723edde22d"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "11",
        'Expectation': "production-violated",
        'Rationale': "SystemLiteral opens with apostrophe but has no matching closing apostrophe. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [11]","ID":"o-p11fail2","URI":"p11fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "f9ce1e514a9e9c327ee22ae0fc65cd157b9fd2ac4ed0e16cc1759039bb65383e"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "11",
        'Expectation': "production-satisfied",
        'Rationale': "Empty double-quoted SystemLiteral is locally legal; extra quote before > violates enclosing NotationDecl. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"production","Key":"82","Expectation":"production-violated","Rationale":"Empty double-quoted SystemLiteral is locally legal; extra quote before > violates enclosing NotationDecl."}]
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [12]","ID":"o-p12fail1","URI":"p12fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "44f58e7bca573460c2117d5c27ba69ddb22b8f496b1bc7ebdfdc64cb644c875c"),
    ({"TYPE":"not-wf","SECTIONS":"2.3 [12]","ID":"o-p12fail2","URI":"p12fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "e179df936a74f6bd5e41722b2f95d7b234dc159edad2efde2074d72ca13dcad5"),
    ({"TYPE":"not-wf","SECTIONS":"2.3 [12]","ID":"o-p12fail3","URI":"p12fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "ef5aed53b6753adc73b38157208ccd499566489aae1f27717c3f9adfb1549f0d"),
    ({"TYPE":"not-wf","SECTIONS":"2.3 [12]","ID":"o-p12fail4","URI":"p12fail4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "a795500c829a836cb5c55d41a06357ba1021cbbe28f96e1d2f759a4bf6b640f4"),
    ({"TYPE":"not-wf","SECTIONS":"2.3 [12]","ID":"o-p12fail5","URI":"p12fail5.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "71dd5add13352c8607a128ef34a9f052f09b76c99116af46e437490064f6809f"),
    ({"TYPE":"not-wf","SECTIONS":"2.3 [12]","ID":"o-p12fail6","URI":"p12fail6.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "5f3d4bb1d0a0caefbd643056775565858d2f4795d0d6503e58b8aca8399d39e7"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "12",
        'Expectation': "production-violated",
        'Rationale': "Public identifier contains a forbidden double quote, backslash, ampersand, angle bracket or TAB. References are not expanded in public identifiers. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.3 [13]","ID":"o-p12fail7","URI":"p12fail7.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "e1d3da7470e75a832bc0d32b5e8f9f09f25a11eeddb17e99d91ea6283082e9b7"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "13",
        'Expectation': "production-violated",
        'Rationale': "Public identifier contains a forbidden double quote, backslash, ampersand, angle bracket or TAB. References are not expanded in public identifiers. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.4 [14]","ID":"o-p14fail1","URI":"p14fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "239d0da415e5609fb7224f7a9c6374719d72160b8954db80b2d963a9e7adc101"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "14",
        'Expectation': "production-violated",
        'Rationale': "Literal less-than is not CharData and is not legal markup here. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.4 [14]","ID":"o-p14fail2","URI":"p14fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "5e2251005cec8dbcce0970042673f7bdac0c628e17770bb2d189eaaf3bf998cf"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "14",
        'Expectation': "production-violated",
        'Rationale': "Bare ampersand is neither CharData nor a complete reference. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.4 [14]","ID":"o-p14fail3","URI":"p14fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "784f7647ee562797c225a4e1ca71ba2d29ac53d0f26f65e02b5dbe3c28b184bd"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "14",
        'Expectation': "production-violated",
        'Rationale': "Literal ]]> is forbidden in CharData. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.5 [15]","ID":"o-p15fail1","URI":"p15fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "1b3f711eccd3be1669ecf5015c3875277784aa759ab3854b3f0689f397e75fca"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "15",
        'Expectation': "production-violated",
        'Rationale': "Comment ends --->, forbidden by Comment grammar. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.5 [15]","ID":"o-p15fail2","URI":"p15fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "b7151c54015612b58db7326067b929a09a15d29b5980df518e9056872c62c56e"),
    ({"TYPE":"not-wf","SECTIONS":"2.5 [15]","ID":"o-p15fail3","URI":"p15fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "e8720afd96f5a4af2bbbd38215a2cba2e1da06c25d4f012e52fd9958f7be8ca7"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "15",
        'Expectation': "production-violated",
        'Rationale': "Double hyphen within comment body is forbidden. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.6 [16]","ID":"o-p16fail1","URI":"p16fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "02e5d4143567bf82ea9a357af76e87ce7f0d0ddbc67fc3645f922dbe5a663126"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "17",
        'Expectation': "production-violated",
        'Rationale': "Reserved target xml is excluded from PITarget; this construct is not an XML declaration. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.6 [16]","ID":"o-p16fail2","URI":"p16fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "26073801fd6e09887b4cf3053ab88c9e5f6fe26c1f8ea72b7d523c0f42bc6d5b"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "16",
        'Expectation': "production-violated",
        'Rationale': "Missing PITarget Name. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.6 [16]","ID":"o-p16fail3","URI":"p16fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "a42c096a0c7a8f71a3c7d509e74b28481f3671d15bb14111064e862d945f854a"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "16",
        'Expectation': "production-violated",
        'Rationale': "+++ after target lacks required S separator. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.7 [18]","ID":"o-p18fail1","URI":"p18fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "9bcf31dc4b4aaa9a1f710e8f92ec9cf8821ea912a114ce4b516d0da3938754a9"),
    ({"TYPE":"not-wf","SECTIONS":"2.7 [18]","ID":"o-p18fail2","URI":"p18fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "ed70bfacf99a794add779445d9461a5648a5b5bd1650e85cfaa1c21dad7c77a1"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "18",
        'Expectation': "production-violated",
        'Rationale': "Inserted whitespace makes CDStart differ from exact <![CDATA[. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.7 [18]","ID":"o-p18fail3","URI":"p18fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "666922e2b41bb74481838e67c345ebcebe2f6bea23d2df37d0e6aea1b0a49387"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "18",
        'Expectation': "production-satisfied",
        'Rationale': "First exact ]]> terminates a locally legal CDSect; apparent nesting is literal CData. The later ]]> outside CDATA violates CharData, not the first CDSect. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"production","Key":"14","Expectation":"production-violated","Rationale":"First exact ]]> terminates a locally legal CDSect; apparent nesting is literal CData. The later ]]> outside CDATA violates CharData, not the first CDSect."}]
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [22]","ID":"o-p22fail1","URI":"p22fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "7f4bea188a1875c35240de64741c700c43312dfe604e5f23b2f9e3192192c0ca"),
    ({"TYPE":"not-wf","SECTIONS":"2.8 [22]","ID":"o-p22fail2","URI":"p22fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "a3884b33a99d4f6c1fe219c2b355286cf6cce12566ec34a5c534188dfbf29600"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "22",
        'Expectation': "production-violated",
        'Rationale': "XMLDecl after whitespace or doctypedecl violates prolog order; reserved xml cannot be PI Misc. Local XMLDecl spelling is legal. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': [{"Kind":"production","Key":"23","Expectation":"production-satisfied","Rationale":"Local XMLDecl spelling is legal; enclosing prolog placement is not."}]
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [23]","ID":"o-p23fail1","URI":"p23fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "52662b002151cac526ad0bda0996469a5950eb166e9f0f9d77174c738009b9fa"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "23",
        'Expectation': "production-violated",
        'Rationale': "Uppercase XML does not match XMLDecl opener and is excluded as PITarget. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [23]","ID":"o-p23fail2","URI":"p23fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "1b931b41e8e5ae271254138dc55c859455e127ec7eef0a18adf3d4c856888811"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "23",
        'Expectation': "production-violated",
        'Rationale': "Required VersionInfo is absent. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [23]","ID":"o-p23fail3","URI":"p23fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "bc08106ba8e24f38619ca6eccb285d46e2cadc269376af96624cd2c504693f7b"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "23",
        'Expectation': "production-violated",
        'Rationale': "EncodingDecl precedes VersionInfo. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [23]","ID":"o-p23fail4","URI":"p23fail4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "46f76288c31b0b40cac35f4ab7060393d3612d35795519aa9bd90e87ce1ec1c2"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "23",
        'Expectation': "production-violated",
        'Rationale': "EncodingDecl follows SDDecl. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [23]","ID":"o-p23fail5","URI":"p23fail5.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "9efd4fe891d48b85e03fd8a02b468edd878ee2d15be28e7e95433918129f08ec"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "23",
        'Expectation': "production-violated",
        'Rationale': "Missing ? before declaration closing >. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [24]","ID":"o-p24fail1","URI":"p24fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "28f39563bdf024c2a383a1200bd24b4acc9ab7149e00490558b3dc66265fddcd"),
    ({"TYPE":"not-wf","SECTIONS":"2.8 [24]","ID":"o-p24fail2","URI":"p24fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "bec93d11fc8bc3457ed9b3b754ce446368eef894a1fe6a0e369501aa35e987a6"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "24",
        'Expectation': "production-violated",
        'Rationale': "VersionInfo quotes around 1.0 do not match. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [25]","ID":"o-p25fail1","URI":"p25fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "b379d9fba0ed74ee3386f48ffbe4357f3abb385344b52fd788bb4c787a88cfbd"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "25",
        'Expectation': "production-violated",
        'Rationale': "Comment between version and equals is not Eq whitespace. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [26]","ID":"o-p26fail1","URI":"p26fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "bc7d5972546842d7af7b2690b120111dd05acd2fb6e735c79c21769d496bf48b"),
    ({"TYPE":"not-wf","SECTIONS":"2.8 [26]","ID":"o-p26fail2","URI":"p26fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "26d605e9456b1a5cd9b76e0348c9b00a30489b8754564f33fbf4e32bde220097"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "26",
        'Expectation': "production-violated",
        'Rationale': "Question mark or caret after 1.0 is excluded by Fifth Edition VersionNum. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [27]","ID":"o-p27fail1","URI":"p27fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "9ca92ef723c7df0061509ed56244bdcd8743a72f11da801c60b23c841c99bd1b"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "27",
        'Expectation': "production-violated",
        'Rationale': "A character reference outside the root is not Misc; reference spelling does not become prolog whitespace. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [28]","ID":"o-p28fail1","URI":"p28fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "1c97a6415447b8a3603b11cfc4b921a1e19f725fe433a867386cb895a5469a3e"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "28",
        'Expectation': "production-violated",
        'Rationale': "Instance <doc/> occurs inside internal subset where declarations, DeclSep or S are required; no root element follows the doctype. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [29]","ID":"o-p29fail1","URI":"p29fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "30f0d75c45c37160673bae0f8bef6e9de1e420e26c412aa6cf108e18a3adb48d"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "29",
        'Expectation': "production-violated",
        'Rationale': "Unknown DUNNO declaration is not a markupdecl alternative. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.9 [32]","ID":"o-p32fail1","URI":"p32fail1.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "9750a31e90ca8db623265f9a309af5e3065d040e151a3a18529cc27440707b9c"),
    ({"TYPE":"not-wf","SECTIONS":"2.9 [32]","ID":"o-p32fail2","URI":"p32fail2.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "194f90b80664a738f27d30d1f5d3576d91dc943145ca5a4418da2320cdd0ed1f"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "32",
        'Expectation': "production-violated",
        'Rationale': "Mismatched SDDecl quote delimiters. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.9 [32]","ID":"o-p32fail3","URI":"p32fail3.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "fa358f9639d76ae5537f456622fbebc2bc59969552e864a9024cea63b37552ca"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "32",
        'Expectation': "production-violated",
        'Rationale': "Missing mandatory S before standalone. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.9 [32]","ID":"o-p32fail4","URI":"p32fail4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "509147a6edc8040d9e7acfb67c7133e365312c63f060afe20a08f3644384fa82"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "32",
        'Expectation': "production-violated",
        'Rationale': "Unquoted yes cannot match SDDecl. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.9 [32]","ID":"o-p32fail5","URI":"p32fail5.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "474025568ed3805b29d6cf1ba29e00ee4f6b5e92fcaede13e56a783b4409c82c"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "32",
        'Expectation': "production-violated",
        'Rationale': "Uppercase YES is not literal lowercase yes or no. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

for attrs, sha in (
    ({"TYPE":"not-wf","SECTIONS":"2.8 [23]","ID":"o-p39fail4","URI":"p39fail4.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "dcf4eaec5190685ca472a42295abbfed8fcc1e5724810ba14291bda9330932e2"),
    ({"TYPE":"not-wf","SECTIONS":"2.8 [23]","ID":"o-p39fail5","URI":"p39fail5.xml","ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes"}, "8436974081f61fd1df4f9c3b77a4365616c9b0cc4282f414c9cbb85d542de045"),
):
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/oasis/' + attrs['URI'], 'Catalog': 'xmlconf/oasis/oasis.xml',
        'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
        'RequiredCompanions': [], 'Kind': 'production', 'Key': "23",
        'Expectation': "production-violated",
        'Rationale': "XMLDecl lacks ? before >; no document element follows, independently violating document grammar. Original bytes decode as UTF-8; no fatal decoding defect precedes grammar. No external companion or selected OUTPUT exists; notation identifiers are inert, not retrieved. TYPE/SECTIONS are historical catalog labels, not verdicts. Static local relevance only; no parsing, validation, output comparison, diagnostic-order or execution credit.",
        'AdditionalRules': []
    }

# #148: default-applicable remaining OASIS chapter-4 and Sun originals.
# 48 OASIS (39 not-wf, 3 invalid, 6 valid); 56 Sun (42 not-wf, 14 valid).
# ENTITIES=none, no edition restriction, XML1.0, namespace-enabled; prior pins
# and the separately authenticated name cohort are not reclassified.
# Group by actual local production, not historical catalog SECTIONS.
for key, expectation, cases in (
    ('51', 'production-satisfied', (
        ({'URI': 'valid/dtd00.xml', 'ID': 'dtd00', 'SECTIONS': '3.2.2 [51]', 'TYPE': 'valid', 'OUTPUT': 'valid/out/dtd00.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '63183867cc3a2979e097c8f4b190aeaa7bf0d8a06edcd37c07c7e308be157dd9', 'Mixed permits both (#PCDATA) and (#PCDATA)* declarations.', []),
    )),
    ('15', 'production-satisfied', (
        ({'URI': 'valid/dtd01.xml', 'ID': 'dtd01', 'TYPE': 'valid', 'SECTIONS': '2.5 [15]', 'OUTPUT': 'valid/out/dtd01.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'debb6beb18ee0c5a6439cb3a8acbd3ee93f17843c417663f5e26b63f33ec2cd2', 'Percent-delimited text inside the comment is not a PE reference.', []),
    )),
    ('46', 'production-satisfied', (
        ({'URI': 'valid/element.xml', 'ID': 'element', 'TYPE': 'valid', 'SECTIONS': '3', 'OUTPUT': 'valid/out/element.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '55f20bbec424fa0f3ec887a817340588dd1b57010bb6219f6a30b5f651df381c', 'EMPTY, ANY and Mixed declarations cover the selected element content forms.', []),
    )),
    ('60', 'production-satisfied', (
        ({'URI': 'valid/required00.xml', 'ID': 'required00', 'TYPE': 'valid', 'OUTPUT': 'valid/out/required00.xml', 'SECTIONS': '3.3.2 [60]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '4500f19d571dcc9c2567299340352d91145af0a43c1fc27c95ed9e9c7f9327e1', 'The CDATA #REQUIRED declaration is grammatical and req is supplied.', [('VC', 'RequiredAttr', 'constraint-satisfied')]),
    )),
    ('32', 'production-satisfied', (
        ({'URI': 'valid/sa01.xml', 'ID': 'sa01', 'TYPE': 'valid', 'SECTIONS': '2.9 [32]', 'OUTPUT': 'valid/out/sa01.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '777ee7b988f8c61b4732802c9c9537322ea92656bafafb3ec3fb0f9059a2738b', 'standalone=yes has an internal DTD; element-content whitespace does not depend on external declarations.', [('VC', 'vc-check-rmd', 'constraint-satisfied')]),
        ({'URI': 'valid/sa02.xml', 'ID': 'sa02', 'TYPE': 'valid', 'SECTIONS': '2.9 [32]', 'OUTPUT': 'valid/out/sa02.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'c20fd51bcdf156016b201686e0857ca0cea3599cc3764f6a128ce6942d6cb98b', 'All declarations causing defaults and tokenized normalization are internal; standalone=yes is consistent. Section 3.3.3 normalization yields legal Name/Nmtoken lists, rather than testing the raw whitespace-bearing attribute spelling against those productions.', [('VC', 'vc-check-rmd', 'constraint-satisfied'), ('production', '7', 'production-satisfied'), ('production', '8', 'production-satisfied')]),
    )),
    ('59', 'production-satisfied', (
        ({'URI': 'valid/sgml01.xml', 'ID': 'v-sgml01', 'SECTIONS': '3.3.1 [59]', 'TYPE': 'valid', 'OUTPUT': 'valid/out/sgml01.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f13e85829325ea80e60044d25889c7638d1767e84bd27c901e01cd13d30936f6', 'final occurs in two different enumerations, not twice in one; cross-attribute token reuse is legal XML.', [('VC', 'NoDuplicateTokens', 'constraint-satisfied')]),
    )),
    ('41', 'production-satisfied', (
        ({'URI': 'valid/v-lang01.xml', 'OUTPUT': 'valid/out/v-lang01.xml', 'ID': 'v-lang01', 'SECTIONS': '2.12 [35]', 'TYPE': 'valid', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '1dc740c22d92d6575ce6ba0f8faa71846a425f1b214d8f9ad761cf220d796bb8', 'The declared xml:lang CDATA attribute is quoted and grammatical. Historical [35]-[37] language productions are not Fifth Edition grammar; section 2.12 language-tag semantics are distinct from Attribute syntax.', []),
        ({'URI': 'valid/v-lang02.xml', 'ID': 'v-lang02', 'SECTIONS': '2.12 [35]', 'TYPE': 'valid', 'OUTPUT': 'valid/out/v-lang02.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '9117dc3ccc2c8504e4a0bc7647f3cab53062189177926b0b88277c67c51b65f9', 'The declared xml:lang CDATA attribute is quoted and grammatical. Historical [35]-[37] language productions are not Fifth Edition grammar; section 2.12 language-tag semantics are distinct from Attribute syntax.', []),
        ({'URI': 'valid/v-lang03.xml', 'ID': 'v-lang03', 'SECTIONS': '2.12 [36]', 'TYPE': 'valid', 'OUTPUT': 'valid/out/v-lang03.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '8cd2d1a91a46beadaa09064da854a8de57e71e58643419c264f1e28043a11987', 'The declared xml:lang CDATA attribute is quoted and grammatical. Historical [35]-[37] language productions are not Fifth Edition grammar; section 2.12 language-tag semantics are distinct from Attribute syntax.', []),
        ({'URI': 'valid/v-lang04.xml', 'ID': 'v-lang04', 'SECTIONS': '2.12 [37]', 'TYPE': 'valid', 'OUTPUT': 'valid/out/v-lang04.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'd45950d96f7dac408698691b3d7a37fc317cf8d3933c566955e909456c7161e3', 'The declared xml:lang CDATA attribute is quoted and grammatical. Historical [35]-[37] language productions are not Fifth Edition grammar; section 2.12 language-tag semantics are distinct from Attribute syntax.', []),
        ({'URI': 'valid/v-lang05.xml', 'ID': 'v-lang05', 'SECTIONS': '2.12 [35]', 'TYPE': 'valid', 'OUTPUT': 'valid/out/v-lang05.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'cb37f8aa47fc0184dedf9dc7f533fbed5d1d34f8eaf3acb9a7c3095bcd3c18a0', 'The declared xml:lang CDATA attribute is quoted and grammatical. Historical [35]-[37] language productions are not Fifth Edition grammar; section 2.12 language-tag semantics are distinct from Attribute syntax.', []),
        ({'URI': 'valid/v-lang06.xml', 'ID': 'v-lang06', 'SECTIONS': '2.12 [37]', 'TYPE': 'valid', 'OUTPUT': 'valid/out/v-lang06.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '360d04249fc133bfa41d9108e53013ec12459f5aae5f871d96e3196100561169', 'The declared xml:lang CDATA attribute is quoted and grammatical. Historical [35]-[37] language productions are not Fifth Edition grammar; section 2.12 language-tag semantics are distinct from Attribute syntax.', []),
    )),
    ('9', 'production-satisfied', (
        ({'URI': 'valid/pe03.xml', 'ID': 'v-pe03', 'SECTIONS': '4.5', 'TYPE': 'valid', 'OUTPUT': 'valid/out/pe03.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f0fe6a3ecaa6a02fea5c92ea8cf4948b781bbe68f2b4b2ab1a201553dc42c4cb', 'EntityValue character references are processed when constructing replacement text; general references are preserved until inclusion (section 4.5). The escaped ampersands do not cause recursive immediate rescanning.', []),
    )),
    ('54', 'production-violated', (
        ({'ID': 'attlist01', 'URI': 'not-wf/attlist01.xml', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [56]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '439632094df043ca2c74248cfac47db2a58fd4c08cfb6bd063fd1e67578964c2', 'The SGML tokenized type is not any XML AttType alternative.', []),
        ({'ID': 'attlist02', 'URI': 'not-wf/attlist02.xml', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [56]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'd36e6a890f89dad2ffafdb921c46eeeaa807ce235b789e6cb4c4715e9f330ab9', 'The SGML tokenized type is not any XML AttType alternative.', []),
        ({'ID': 'attlist04', 'URI': 'not-wf/attlist04.xml', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [56]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '6157367b4bc834e2f12702c3135172f0278339cea261e63d9082022d510ce0cf', 'The SGML tokenized type is not any XML AttType alternative.', []),
        ({'ID': 'attlist05', 'URI': 'not-wf/attlist05.xml', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [56]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '23a7f8f53b7f10a1a34433fe773e616db34d5af90adb5d62ae782dbe06549d95', 'The SGML tokenized type is not any XML AttType alternative.', []),
        ({'ID': 'attlist06', 'URI': 'not-wf/attlist06.xml', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [56]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '6af593c79baf0eba79bfc249bfc6fbdbded5b7b5b2b344306ac9c46c6a5034fc', 'The SGML tokenized type is not any XML AttType alternative.', []),
        ({'URI': 'not-wf/attlist07.xml', 'ID': 'attlist07', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [56]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'fca34b51e230ae628d97167978cf587ab6f5c21decb0d2576157f71d9e2e28fa', 'The SGML tokenized type is not any XML AttType alternative.', []),
    )),
    ('59', 'production-violated', (
        ({'ID': 'attlist03', 'URI': 'not-wf/attlist03.xml', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [59]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '979d079a7279099d68e12caf234faab1e6c32970699cbdf5c957bd607c82a1e9', 'Enumeration separators are commas, not the required vertical bars.', []),
    )),
    ('60', 'production-violated', (
        ({'URI': 'not-wf/attlist08.xml', 'ID': 'attlist08', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [56]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '256058974b6366d4f0f2061d57030f8699c01260d504df4a8a6359831d4111f5', '#CURRENT is not an XML DefaultDecl alternative.', []),
        ({'URI': 'not-wf/attlist09.xml', 'ID': 'attlist09', 'TYPE': 'not-wf', 'SECTIONS': '3.3.1 [56]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '0dbef8951de6fb33cacac0c228cd1d4a8d788358fa73cfde044e084d3e6406d0', '#CONREF is not an XML DefaultDecl alternative.', []),
    )),
    ('40', 'production-violated', (
        ({'URI': 'not-wf/attlist10.xml', 'ID': 'attlist10', 'TYPE': 'not-wf', 'SECTIONS': '3.1 [40]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'c49bad4d0d2e0219ca23b9d8e1b3dcebf87ad08c346b46efcd3da533c6842fc6', 'Adjacent attributes lack the mandatory separating S in STag.', []),
    )),
    ('44', 'production-violated', (
        ({'URI': 'not-wf/attlist11.xml', 'ID': 'attlist11', 'TYPE': 'not-wf', 'SECTIONS': '3.1 [44]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '6322ecb08b455083a771a3cfb37dff8718e88e03e00790495bc695d1905e16c5', 'Adjacent attributes lack the mandatory separating S in EmptyElemTag.', []),
    )),
    ('47', 'production-violated', (
        ({'URI': 'not-wf/sgml13.xml', 'ID': 'sgml13', 'TYPE': 'not-wf', 'SECTIONS': '3.2.1 [47]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'e696875eb92bf6bfe3dd4a5c1e6616fde15650a22b9c41d8e404fc7971728d59', 'Ampersand-separated unordered groups are not XML children syntax.', []),
    )),
    ('48', 'production-violated', (
        ({'URI': 'not-wf/content01.xml', 'ID': 'content01', 'TYPE': 'not-wf', 'SECTIONS': '3.2.1 [48]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f575a71035f7048149ef371b9adc8503dae2a43524be99ab475ae7632fe46f03', 'Whitespace intervenes between the nested group and its occurrence indicator.', []),
        ({'URI': 'not-wf/content02.xml', 'ID': 'content02', 'TYPE': 'not-wf', 'SECTIONS': '3.2.1 [48]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '898f13a0fe2a0ba09b0e47feb0f14f08a555b37e3dcab8d20dc4612e9c503592', 'Whitespace intervenes between the nested group and its occurrence indicator.', []),
        ({'URI': 'not-wf/content03.xml', 'ID': 'content03', 'TYPE': 'not-wf', 'SECTIONS': '3.2.1 [48]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '956633355dc085a76e81fa05c80841b06272f3b2bae64a5ddb789809514c26ee', 'Whitespace intervenes between the Name particle and its occurrence indicator.', []),
    )),
    ('50', 'production-violated', (
        ({'URI': 'not-wf/dtd00.xml', 'ID': 'nwf-dtd00', 'TYPE': 'not-wf', 'SECTIONS': '3.2.1 [55]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'e54a69c20db628cecdce89187559ebc7fd3e304f910704ba417decd9c4115a79', 'A comma is missing between sequence particles; historical [55] is StringType, not seq.', []),
        ({'URI': 'not-wf/dtd01.xml', 'ID': 'nwf-dtd01', 'TYPE': 'not-wf', 'SECTIONS': '3.2.1 [55]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'cbf2d2df0a7ea737b2e47883b3b8497abcbf98c87c96254786114f4411f75873', 'A sequence mixes comma and vertical-bar separators; historical [55] is not this production.', []),
    )),
    ('69', 'production-violated', (
        ({'URI': 'not-wf/dtd02.xml', 'ID': 'dtd02', 'TYPE': 'not-wf', 'SECTIONS': '4.1 [69]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'ce5d6dc4fa57f98bebe92a7ecd3ad33d6b76dfc4a8dddbd957a559934e31d1fb', 'Whitespace follows percent before the PE Name.', []),
        ({'URI': 'not-wf/dtd03.xml', 'ID': 'dtd03', 'TYPE': 'not-wf', 'SECTIONS': '4.1 [69]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'fe36d530e3b48d4b8b45c918d2c67d2c05f532727f5ac79d912fa79602f9b9c5', 'Whitespace intervenes before the PE-reference semicolon.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [69]', 'ID': 'o-p69fail1', 'URI': 'p69fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '3d5cff59ba566ff47c1c1f9edd6dd95f7c8ede0af60dd61d027d2230af3c11e1', 'The PE reference lacks its semicolon.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [69]', 'ID': 'o-p69fail2', 'URI': 'p69fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '5de6c0cc592c20efec82d22b4598bfb7bda5d912bf1fbbe3f2b409b801000732', 'Whitespace follows the percent sign.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [69]', 'ID': 'o-p69fail3', 'URI': 'p69fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'abfa5061084a1a566e092c25efe0fb9a4689764da0cbd86a1c4ae90b84b3953b', 'Whitespace intervenes before the semicolon.', []),
    )),
    ('75', 'production-violated', (
        ({'URI': 'not-wf/dtd04.xml', 'ID': 'dtd04', 'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [75]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '1444b068e7f47a44c2a1a292221f4fbe0399ceab75615abab2b85d4c670d0f73', 'PUBLIC identifier is not quoted as PubidLiteral. The external entity is not referenced.', []),
        ({'URI': 'not-wf/dtd05.xml', 'ID': 'dtd05', 'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [75]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '545e9aa3aa6ba003d90efc0bae744a7b4d2700c493f764c2a761c8e8ca4e0c53', 'SYSTEM identifier is not quoted as SystemLiteral. The external entity is not referenced.', []),
        ({'URI': 'not-wf/pubid05.xml', 'ID': 'pubid05', 'TYPE': 'not-wf', 'SECTIONS': '2.3 [12]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '61dde0a79fa6770dae7bb94e941dd7f2b814790efed5fb9597df15702204af38', 'PUBLIC entity ExternalID lacks its mandatory SystemLiteral; notation PublicID rules do not apply.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [75]', 'ID': 'o-p75fail1', 'URI': 'p75fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f74c40805a7c7b094ea294c493c25457aa6bdb10a28d4724f880e4e624d99f5b', 'PUBLIC lacks separating S before PubidLiteral.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [75]', 'ID': 'o-p75fail2', 'URI': 'p75fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f099402cfa947409ad6c22f29d356894c3ebd87341e4bdff98f503be2a9ff3d9', 'SYSTEM lacks separating S before SystemLiteral.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [75]', 'ID': 'o-p75fail3', 'URI': 'p75fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '70159c3d53a2fd2dddc4b38754c606a3f5a5442f3afaa41343cf3ca852b91d6f', 'PubidLiteral and SystemLiteral lack separating S.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [75]', 'ID': 'o-p75fail4', 'URI': 'p75fail4.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '903c965488fada5691749ca45c4604e14d27ada6b6a24aea24228e73256dec64', 'SYSTEM accepts one SystemLiteral, not two.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [75]', 'ID': 'o-p75fail5', 'URI': 'p75fail5.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '5cb20b65458495bf82902a09dd948a9536cd57834751541799181fe39824e1ca', 'PUBLIC requires SystemLiteral directly after PubidLiteral and S, not a SYSTEM keyword.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [75]', 'ID': 'o-p75fail6', 'URI': 'p75fail6.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'ea30b9d327dadffab804043b382ef421f98934435dc63aeffe59f296844eb668', 'PUBLIC entity ExternalID requires a SystemLiteral.', []),
    )),
    ('43', 'production-violated', (
        ({'URI': 'not-wf/element02.xml', 'ID': 'element02', 'TYPE': 'not-wf', 'SECTIONS': '3.1 [43]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '36d4b70cc4a1f6db52474c0e17311bd76445eca0564f862045d8f72da66787f3', 'Percent after less-than cannot begin an XML content markup alternative. The script-like text is inspected only, never executed.', []),
        ({'URI': 'not-wf/element03.xml', 'ID': 'element03', 'TYPE': 'not-wf', 'SECTIONS': '3.1 [43]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '0bcf06f6c22fc153ec4fe00222bcc0a2815ff2cb8ff17d81121617a4c9f0f619', 'Percent after less-than cannot begin an XML content markup alternative. The script-like text is inspected only, never executed.', []),
        ({'URI': 'not-wf/element04.xml', 'ID': 'element04', 'TYPE': 'not-wf', 'SECTIONS': '3.1 [43]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '0ba4cb0e654408f272547c2370f7316e8085aced5e6f51043315de523b888f81', 'An ELEMENT declaration is not allowed in element content.', []),
    )),
    ('16', 'production-violated', (
        ({'URI': 'not-wf/pi.xml', 'ID': 'pi', 'TYPE': 'not-wf', 'SECTIONS': '2.6 [16]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'ac9ad625f4cb1c78b2d842eb7cacebfa2e7c0ecd9ebe022238ff3494e0273bc4', 'Plus after the PI target is neither separating S nor the closing delimiter.', []),
    )),
    ('12', 'production-violated', (
        ({'URI': 'not-wf/pubid01.xml', 'ID': 'pubid01', 'TYPE': 'not-wf', 'SECTIONS': '2.3 [12]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '6260153f38793e05a51b7f253c8ad77bf46b12d1dbf36991fe0ed03b93c85e70', 'The literal ampersand in the public identifier is forbidden PubidChar; references are not expanded here.', []),
        ({'URI': 'not-wf/pubid02.xml', 'ID': 'pubid02', 'TYPE': 'not-wf', 'SECTIONS': '2.3 [12]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f25084931f8c26b6439392e7ab68cec81df488f9dc1fbb21a071dbe34e926e4c', 'Angle brackets are forbidden PubidChar.', []),
        ({'URI': 'not-wf/pubid03.xml', 'ID': 'pubid03', 'TYPE': 'not-wf', 'SECTIONS': '2.3 [12]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'bb82d959e999c8bfb2c55cbccd49d1afa7d00b2ec156956591926b09469ff67e', 'Square brackets are forbidden PubidChar.', []),
        ({'URI': 'not-wf/pubid04.xml', 'ID': 'pubid04', 'TYPE': 'not-wf', 'SECTIONS': '2.3 [12]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '31fcd989722d16505fd9eef41798587f9d98ce63effee1befd8d6d48f9280778', 'Braces are forbidden PubidChar.', []),
    )),
    ('39', 'production-violated', (
        ({'URI': 'not-wf/sgml01.xml', 'ID': 'sgml01', 'TYPE': 'not-wf', 'SECTIONS': '3 [39]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '4c61134cec2de344cfdecb938a918edf5dd6d670c982e5f5c75b42fd987c2161', 'The start tag has no matching end tag.', []),
    )),
    ('22', 'production-violated', (
        ({'URI': 'not-wf/sgml02.xml', 'ID': 'sgml02', 'TYPE': 'not-wf', 'SECTIONS': '2.8 ', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '28711c410b31f89ef5f640148c69f2ac83a3d192a10e17c06a1eb58901e01d46', 'Leading whitespace prevents an XMLDecl at the document beginning; xml cannot instead be a PITarget.', [('production', '17', 'production-violated')]),
    )),
    ('15', 'production-violated', (
        ({'URI': 'not-wf/sgml03.xml', 'ID': 'sgml03', 'TYPE': 'not-wf', 'SECTIONS': '2.5 [15]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '2b9bf25ceea722758a3854096ed77da1309381ee01661b7d5b2231cfc4800cb3', 'The comment contains an interior double hyphen.', []),
    )),
    ('52', 'production-violated', (
        ({'URI': 'not-wf/sgml04.xml', 'ID': 'sgml04', 'TYPE': 'not-wf', 'SECTIONS': '3.3 [52]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'b4f3493f5d6b2adadd26342bb25caaad25baca81c436246d3e614ca152689984', 'AttlistDecl requires a single Name, not an SGML name group.', []),
        ({'URI': 'not-wf/sgml06.xml', 'ID': 'sgml06', 'TYPE': 'not-wf', 'SECTIONS': '3.3 [52]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '04447d47ca85a031aa67eff01da78afd77cd9c504331ec9fe9bf067e5e9ad63e', 'AttlistDecl requires a Name, not #ALL.', []),
    )),
    ('45', 'production-violated', (
        ({'URI': 'not-wf/sgml05.xml', 'ID': 'sgml05', 'TYPE': 'not-wf', 'SECTIONS': '3.2 [45]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f740a6d8c3fa1f11d6cfbdf80b990fd382b83bc1662706ad558c8192ff18d2de', 'ElementDecl requires a single Name, not an SGML name group.', []),
        ({'URI': 'not-wf/sgml07.xml', 'ID': 'sgml07', 'TYPE': 'not-wf', 'SECTIONS': '3.2 [45]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'd7a22671aaffc1ca4e53232db8e084dec9b5254131f62c8dbe98db23dcccdbdc', 'SGML tag-minimization indicators are not part of ElementDecl.', []),
        ({'URI': 'not-wf/sgml08.xml', 'ID': 'sgml08', 'TYPE': 'not-wf', 'SECTIONS': '3.2 [45]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '12f4daf430b8d0acd2e279f724e18c929b85fc63200d8c2101e0ee08fe6b54ec', 'SGML tag-minimization indicators are not part of ElementDecl.', []),
        ({'URI': 'not-wf/sgml09.xml', 'ID': 'sgml09', 'TYPE': 'not-wf', 'SECTIONS': '3.2 [45]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '4dcb52ef77553395bbfe7e52d35d8e1a564dff19d3700fd0d2ad43573da1c3f8', 'SGML exclusion suffix is not part of ElementDecl.', []),
        ({'URI': 'not-wf/sgml10.xml', 'ID': 'sgml10', 'TYPE': 'not-wf', 'SECTIONS': '3.2 [45]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '1174e3a030a699f4c268a500a869ff9216e59356f6ae4cda939c699d7583b297', 'SGML inclusion suffix is not part of ElementDecl.', []),
    )),
    ('46', 'production-violated', (
        ({'URI': 'not-wf/sgml11.xml', 'ID': 'sgml11', 'TYPE': 'not-wf', 'SECTIONS': '3.2 [46]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '2767e64764b2081511579a9002407943b57e7fc8765092029c6c09676498b296', 'CDATA is not an XML contentspec keyword.', []),
        ({'URI': 'not-wf/sgml12.xml', 'ID': 'sgml12', 'TYPE': 'not-wf', 'SECTIONS': '3.2 [46]', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '102848988ccfc166f93163c7ae83400d40d6654a59a88d8142bee6fd3b5ade45', 'RCDATA is not an XML contentspec keyword.', []),
    )),
    ('68', 'production-satisfied', (
        ({'TYPE': 'valid', 'SECTIONS': '4.1 [68]', 'ID': 'o-p68pass1', 'URI': 'p68pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '7611af7eb1375acce5a1277db026d20dbe2706123aeb5176f0f331cea62f44c4', 'The declared ent references are delimited correctly; a character reference producing ampersand is not rescanned as a reference delimiter.', []),
    )),
    ('70', 'production-satisfied', (
        ({'TYPE': 'valid', 'SECTIONS': '4.2 [70]', 'ID': 'o-p70pass1', 'URI': 'p70pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '422415fce5ba49569008740b1ec5d76018f89fbd88fd60c5e9ea23f6c8c8e76d', 'Both general and parameter entity declarations match EntityDecl.', []),
    )),
    ('71', 'production-satisfied', (
        ({'TYPE': 'valid', 'SECTIONS': '4.2 [71]', 'ID': 'o-p71pass1', 'URI': 'p71pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '42ec93967314899cb727eb9a34b1c3d5ade6a4fa0423f8fe995b5c012b12fbba', 'Both general entity declarations have the required Name, whitespace and quoted value.', []),
    )),
    ('72', 'production-satisfied', (
        ({'TYPE': 'valid', 'SECTIONS': '4.2 [72]', 'ID': 'o-p72pass1', 'URI': 'p72pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '41de542f0e856969b5fe33e927147c7816f6f82ccbb38ed58f9714b784bea11d', 'Both PE declarations have the required percent, whitespace, Name and quoted value.', []),
    )),
    ('73', 'production-satisfied', (
        ({'TYPE': 'valid', 'SECTIONS': '4.2 [73]', 'ID': 'o-p73pass1', 'URI': 'p73pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '6cea7130681ee40dda5091f7a095d5ab065dde8e4e343368308a0b88ec3c4389', 'Internal, external parsed and external unparsed general entity definitions are legal alternatives. External entities are declared but never referenced.', []),
    )),
    ('76', 'production-satisfied', (
        ({'TYPE': 'valid', 'SECTIONS': '4.2.2 [76]', 'ID': 'o-p76pass1', 'URI': 'p76pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '9e383d60b668f899d7cf6a6d05e0bb2e6e9c072bfcc8db1547c2a04ce027e7dc', 'Both unparsed entity declarations have legal NDATA suffixes and a declared notation; unparsed identifiers are inert, not fetched.', []),
    )),
    ('66', 'production-satisfied', (
        ({'TYPE': 'invalid', 'SECTIONS': '4.1 [66]', 'ID': 'o-p66pass1', 'URI': 'p66pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'a4b7e21ecb563891b10d354482aca6ab294f4ca4e1bf470c6a17c3dff435eb63', 'All decimal and hexadecimal references are grammatical and denote permitted Char scalars. No DTD declares doc. The undeclared document element violates Element Valid VC; this is validity-only, not malformed local syntax.', [('VC', 'elementvalid', 'constraint-violated')]),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [66]', 'ID': 'o-p66fail5', 'URI': 'p66fail5.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '9b3e0126e85b6dc174152d3502f09657bc03d85297b7f92c69bb8d02dbb5b183', 'The decimal reference denotes U+0005, excluded by Char [2].', [('WFC', 'wf-Legalchar', 'constraint-violated')]),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [66]', 'ID': 'o-p66fail6', 'URI': 'p66fail6.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'dcf23a3a3fa9187f14e6c7b5d4266929eaa2d4ff829ca56796758dfedd061941', 'The two references denote surrogate code points, individually excluded by Char [2]; they are not combined as a UTF-16 surrogate pair.', [('WFC', 'wf-Legalchar', 'constraint-violated')]),
    )),
    ('74', 'production-satisfied', (
        ({'TYPE': 'invalid', 'SECTIONS': '4.2 [74]', 'ID': 'o-p74pass1', 'URI': 'p74pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '32dde4e5856526322dd08228a11b284b2288b9f29db8454a7f3e0999d78218d1', 'Both internal and external PE definitions are grammatical; the external PE is never referenced. No element declaration exists. The undeclared document element violates Element Valid VC; this is validity-only, not malformed local syntax.', [('VC', 'elementvalid', 'constraint-violated')]),
    )),
    ('75', 'production-satisfied', (
        ({'TYPE': 'invalid', 'SECTIONS': '4.2.2 [75]', 'ID': 'o-p75pass1', 'URI': 'p75pass1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'c2f977af4b1cd721c20781bbbc1b884b7b6edf7d710d610f572089bdf7137a74', 'SYSTEM and PUBLIC external identifiers are grammatical, with mandatory literals and whitespace; none of these entities is referenced. No element declaration exists. The undeclared document element violates Element Valid VC; this is validity-only, not malformed local syntax.', [('VC', 'elementvalid', 'constraint-violated')]),
    )),
    ('66', 'production-violated', (
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [66]', 'ID': 'o-p66fail1', 'URI': 'p66fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '8b489a57b833475e0d7ef2140aa17722f1655bcb546759f3fe34c2b66af7e41e', 'The decimal character reference lacks its terminating semicolon.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [66]', 'ID': 'o-p66fail2', 'URI': 'p66fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'e972e12f125ff6c55475367a0e0fc654cdcd35dbf5f2583c7463835ee7474350', 'Whitespace is forbidden between hash and decimal digits.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [66]', 'ID': 'o-p66fail3', 'URI': 'p66fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '125d6ba442fab3ecaec951c6dce58542b6be74d5c7872bf66aac8ce7f56eb97c', 'A is not a decimal digit.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [66]', 'ID': 'o-p66fail4', 'URI': 'p66fail4.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f9deb10b0548ae44f0bc8f4b04ce73140468ff42ad7a7a022869b4c3921a483e', 'G is not a hexadecimal digit.', []),
    )),
    ('68', 'production-violated', (
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [68]', 'ID': 'o-p68fail1', 'URI': 'p68fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '764c7fa38c263ad7112a5012142ecdaab4f323b338d339b3acadc073064eb9d5', 'The entity reference lacks its semicolon.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [68]', 'ID': 'o-p68fail2', 'URI': 'p68fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'dd082dca6cf43bceccda3f8af64e9c702a1270a7d8e1a53704db75867d6a8701', 'Whitespace follows the ampersand.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.1 [68]', 'ID': 'o-p68fail3', 'URI': 'p68fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '52fadd2100c87ab1a0d9d8eb5d0095393cab10a4f3d49ff00692c6e639555aa8', 'Whitespace intervenes before the semicolon.', []),
    )),
    ('70', 'production-violated', (
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [70]', 'ID': 'o-p70fail1', 'URI': 'p70fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f7fefe3c1dd9269f7641b4de2e15ce5da4cfb21060aff88823b02693fb227f2a', 'Ampersand cannot introduce either GEDecl or PEDecl after ENTITY.', []),
    )),
    ('71', 'production-violated', (
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [71]', 'ID': 'o-p71fail1', 'URI': 'p71fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'fdf7d20ae982a5eb97692411051a396f30aadd11bb3d4c28c95a3ec8e9c9d00c', 'Mandatory S after the entity Name is missing.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [71]', 'ID': 'o-p71fail2', 'URI': 'p71fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '93bcac76ce5cceaa51873d3db6ac3680facaa1425672cd2c300ebdec547c789b', 'The entity Name starts with hyphen, excluded by NameStartChar.', [('production', '5', 'production-violated')]),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [71]', 'ID': 'o-p71fail3', 'URI': 'p71fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'f9736f0c1c7b02d2cecb7e6a89fdd8403783757803298af79e9988ce71031e2c', 'Whitespace splits the fixed ENTITY opening delimiter.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [71]', 'ID': 'o-p71fail4', 'URI': 'p71fail4.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '5bd81abc93d613d9fd3daac277afe0aba9e6ffb3ee568766d71cc62a4b7f9cb0', 'Mandatory S after ENTITY is missing.', []),
    )),
    ('72', 'production-violated', (
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [72]', 'ID': 'o-p72fail1', 'URI': 'p72fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '1a1bf5a10d4d853ae8977cc8eec935256acff8ef2eb12aedd5b957d6c409a673', 'Mandatory S before percent is missing.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [72]', 'ID': 'o-p72fail2', 'URI': 'p72fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'fb918ec4bec662a3e05fdec597b0140a5a51516154ff8bf9379515b60dd45bf0', 'Mandatory S after percent is missing.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [72]', 'ID': 'o-p72fail3', 'URI': 'p72fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '3806ac7840df99537db21e84b6a2c58c5f08ad8ac017b89ae44f7deb1145e14f', 'Mandatory S after the PE Name is missing.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [72]', 'ID': 'o-p72fail4', 'URI': 'p72fail4.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '9e89fe54c190fbc88bea6b294ffcb590f6f499f84cb73ed737bbb3dc2a5fa2de', 'The PE Name starts with period, excluded by NameStartChar.', [('production', '5', 'production-violated')]),
    )),
    ('73', 'production-violated', (
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [73]', 'ID': 'o-p73fail1', 'URI': 'p73fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '45d58c98ede11e4f2341d4efd9496bf9fcc42bf8a1af187fddf3074cdd2e694d', 'CDATA is not an EntityDef alternative.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [73]', 'ID': 'o-p73fail2', 'URI': 'p73fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '9da79ba6e6018505991da7c6d9a641728db55d9e7dd7bd2441bbad65cc970b8a', 'Two quoted values cannot form one EntityDef.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [73]', 'ID': 'o-p73fail3', 'URI': 'p73fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'db7427aaf829483bdcc35300decb1cc4a73fee49c61ef90151c9f4b44c94fe9e', 'NDATA cannot follow an internal EntityValue.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [73]', 'ID': 'o-p73fail4', 'URI': 'p73fail4.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '350a0d358ab597da0ebb1e3e6f52dd52cca23a18220ca81463a1f12d5332a40e', 'The entity definition is absent.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [73]', 'ID': 'o-p73fail5', 'URI': 'p73fail5.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '348b76b4ff401347de4414adb7bc173b51f60272340b40d3f1a0e7b19aaa5825', 'NDATA alone lacks both EntityValue and ExternalID.', []),
    )),
    ('74', 'production-violated', (
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [74]', 'ID': 'o-p74fail1', 'URI': 'p74fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'e0fdfe0e0856f5e98f138cbabf12065d2015d1c552db0b943181f088c955db0c', 'PE definitions do not permit NDATA.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [74]', 'ID': 'o-p74fail2', 'URI': 'p74fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '96620d8c154c068095989fdadadb0eb3e77de243d9a457680fa3d30128f19f7c', 'The PE definition is absent.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2 [74]', 'ID': 'o-p74fail3', 'URI': 'p74fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '4ea5fb46f8086a42b47c2abe616bbbec184a0170d935b0f424128f9ba0d53d30', 'An EntityValue followed by ExternalID cannot form one PEDef.', []),
    )),
    ('76', 'production-violated', (
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [76]', 'ID': 'o-p76fail1', 'URI': 'p76fail1.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '40207a52c93c66d899eaa47ec410951e668fcddaad602960f35a6eea02e64e24', 'Separating S before NDATA is absent.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [76]', 'ID': 'o-p76fail2', 'URI': 'p76fail2.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, 'b8523be84faa72918d9ddaeba843367793d9f365851190486e823f64ebc69c04', 'Lowercase ndata is not the fixed NDATA keyword.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [76]', 'ID': 'o-p76fail3', 'URI': 'p76fail3.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '3e65cf8d200dfcfd092bab3957eed10c5d2236a7a043e138e659a1c5b0492fad', 'NDATA lacks its required S and Name.', []),
        ({'TYPE': 'not-wf', 'SECTIONS': '4.2.2 [76]', 'ID': 'o-p76fail4', 'URI': 'p76fail4.xml', 'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes'}, '436f58fecef01dbf170c7ec9bedf2cba7935d4cf82093f87874dd89135928079', 'The NDATA Name begins with hyphen; a later notation declaration also has an illegal Name.', [('production', '5', 'production-violated')]),
    )),
):
    for attrs, sha, detail, additional in cases:
        oasis = attrs['ID'].startswith('o-')
        category = attrs['TYPE']
        rationale = detail + (
            ' Original bytes decode strictly as UTF-8; no fatal encoding defect precedes grammar.'
            ' Required companions are explicitly empty: external identifiers here are unreferenced'
            ' declarations or inert notation/unparsed identifiers, never retrieval authority.'
            ' Catalog TYPE and SECTIONS are historical metadata, not a parser verdict.'
            ' Selected OUTPUT, when present, remains the original catalog identity, not an invented oracle.'
            ' Static original-byte relevance only; no parsing, validation, output comparison,'
            ' resource retrieval, diagnostic ordering or execution credit.')
        CURATED_PRODUCTIONS[attrs['ID']] = {
            'Member': ('xmlconf/oasis/' if oasis else 'xmlconf/sun/') + attrs['URI'],
            'Catalog': 'xmlconf/oasis/oasis.xml' if oasis else f'xmlconf/sun/sun-{category}.xml',
            'CatalogAttributes': attrs, 'Sha256': sha, 'Profile': 'XML10-ed5',
            'RequiredCompanions': [], 'Kind': 'production', 'Key': key,
            'Expectation': expectation, 'Rationale': rationale,
            'AdditionalRules': [
                {'Kind': kind, 'Key': rule, 'Expectation': result, 'Rationale': rationale,
                 **({'RequiresValidation': True} if kind == 'production' and rule in ('7', '8') else {})}
                for kind, rule, result in additional]
        }

# Remaining mandatory applicable XMLTEST chapter 2 originals (66 not-wf / 34 valid).
# First raw SECTIONS token selects the chapter, never the local production role.
# Pinned original.zip and dated Fifth Edition REC; static byte review only.
for key, expectation, attrs, sha, detail, additional, output in (
    ('5', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-002', 'URI': 'not-wf/sa/002.xml', 'SECTIONS': '2.3 [4]'}, '4f2607e43da9c9477811338c428f9b6fdddcdb25507f1d995384e521b41c884f', 'Name starts with a period or digit, excluded by NameStartChar.', [], None),
    ('16', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-003', 'URI': 'not-wf/sa/003.xml', 'SECTIONS': '2.6 [16]'}, 'fd936ea59beeaed29e7923a576865375b52aaae589636b1508a168ac2a12d2f2', 'PI lacks its required target or closing question-mark/greater-than delimiter.', [], None),
    ('16', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-004', 'URI': 'not-wf/sa/004.xml', 'SECTIONS': '2.6 [16]'}, '1978ca07e38783b2605db5c1e663144fb10e4b61309d965e8cbed2f365a46787', 'PI lacks its required target or closing question-mark/greater-than delimiter.', [], None),
    ('16', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-005', 'URI': 'not-wf/sa/005.xml', 'SECTIONS': '2.6 [16]'}, 'ec9bef1a92d7dbe9b1f10e30325577c95842527d438aefedb0e84c1fbf8598c9', 'PI lacks its required target or closing question-mark/greater-than delimiter.', [], None),
    ('15', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-006', 'URI': 'not-wf/sa/006.xml', 'SECTIONS': '2.5 [16]'}, '4faadb9342b3a4c17b2ad203022e4508953ee7eaf7860448469dc817ebc76382', 'Comment is unterminated, contains an internal double hyphen, or ends with three hyphens.', [], None),
    ('5', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-008', 'URI': 'not-wf/sa/008.xml', 'SECTIONS': '2.3 [5]'}, 'a524830ed8cd602089f74510d60242669dec71872d088a79ed1e6ec09c4352f2', 'Name starts with a period or digit, excluded by NameStartChar.', [], None),
    ('10', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-012', 'URI': 'not-wf/sa/012.xml', 'SECTIONS': '2.3 [10]'}, '123439eebea52b8ff7fb39f95129ade5e36d889b88a718d20c25ddafc81a7fbe', 'AttValue is unquoted, has mismatched or missing closing quotes, contains literal less-than, or has an incomplete reference; entity replacement quotes do not close the physical literal.', [], None),
    ('10', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-013', 'URI': 'not-wf/sa/013.xml', 'SECTIONS': '2.3 [10]'}, '30f4b929abf8eb0ef5e0d459f4e87cd3cce27242a62d74d7e177ae178683feb6', 'AttValue is unquoted, has mismatched or missing closing quotes, contains literal less-than, or has an incomplete reference; entity replacement quotes do not close the physical literal.', [], None),
    ('10', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-014', 'URI': 'not-wf/sa/014.xml', 'SECTIONS': '2.3 [10]'}, '01cdd05cd60496c4ab3975f1985bf10df9b4c596e76a8eaedca376aa585f3aa2', 'AttValue is unquoted, has mismatched or missing closing quotes, contains literal less-than, or has an incomplete reference; entity replacement quotes do not close the physical literal.', [], None),
    ('18', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-017', 'URI': 'not-wf/sa/017.xml', 'SECTIONS': '2.7 [18]'}, 'a27ce6e13ead5ee353552d85d2bd2247edcfb66a252b3de74d8c89ec4fe6c3eb', 'CDATA section is unterminated or its opening delimiter is not exact and case-sensitive.', [], None),
    ('18', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-018', 'URI': 'not-wf/sa/018.xml', 'SECTIONS': '2.7 [19]'}, '4c050212d709670e65575c8049b0284da40091bb7600ae80be990e8fd5e1d64f', 'CDATA section is unterminated or its opening delimiter is not exact and case-sensitive.', [], None),
    ('10', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-020', 'URI': 'not-wf/sa/020.xml', 'SECTIONS': '2.3 [10]'}, 'f7e9792328ac1339699201dfa0bdcf5ce7e2fdfd46d7029f508faea754f0f7c0', 'AttValue is unquoted, has mismatched or missing closing quotes, contains literal less-than, or has an incomplete reference; entity replacement quotes do not close the physical literal.', [], None),
    ('10', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-021', 'URI': 'not-wf/sa/021.xml', 'SECTIONS': '2.3 [10]'}, 'f0a727a0a0df998d33650560c816660ef2135d618b85de0dca3062bff54f738b', 'AttValue is unquoted, has mismatched or missing closing quotes, contains literal less-than, or has an incomplete reference; entity replacement quotes do not close the physical literal.', [], None),
    ('5', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-023', 'URI': 'not-wf/sa/023.xml', 'SECTIONS': '2.3 [5]'}, '26ba7ab33b998e87ed1411ac6045d997a66134c9120e9ca9d9080d7e83607f1f', 'Name starts with a period or digit, excluded by NameStartChar.', [], None),
    ('5', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-024', 'URI': 'not-wf/sa/024.xml', 'SECTIONS': '2.3 [5]'}, '6ea4b838a87b5f6f98b0a4fc9f51c61693e55b8429957438cdaa8077b666c219', 'Name starts with a period or digit, excluded by NameStartChar.', [], None),
    ('14', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-025', 'URI': 'not-wf/sa/025.xml', 'SECTIONS': '2.4 [14]'}, '4be90368f0a9acfb3b102c65ba0ea99852a6ad2a0c30769b005e42a4cc2893e4', 'Character data contains forbidden literal CDATA closing delimiter.', [], None),
    ('14', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-026', 'URI': 'not-wf/sa/026.xml', 'SECTIONS': '2.4 [14]'}, '9db3402d9d62b52f23f83c5c87267fe965567471f00620901e5530210b6450b6', 'Character data contains forbidden literal CDATA closing delimiter.', [], None),
    ('15', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-027', 'URI': 'not-wf/sa/027.xml', 'SECTIONS': '2.5 [15]'}, '0314eab3b0ed40b8191a1b914c0c0569876b81b8f5ffbe9255772282761831a0', 'Comment is unterminated, contains an internal double hyphen, or ends with three hyphens.', [], None),
    ('16', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-028', 'URI': 'not-wf/sa/028.xml', 'SECTIONS': '2.6 [16]'}, '07293568f618e64757138992ac117690e4125757c76eee026269f6cc8317b3d4', 'PI lacks its required target or closing question-mark/greater-than delimiter.', [], None),
    ('14', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-029', 'URI': 'not-wf/sa/029.xml', 'SECTIONS': '2.4 [14]'}, '20a1018ff90a2b9752b392bff19cf341516cee34836e7d85bc5c50bb52b3d5af', 'Character data contains forbidden literal CDATA closing delimiter.', [], None),
    ('1', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-036', 'URI': 'not-wf/sa/036.xml', 'SECTIONS': '2.8 [27]'}, '8c59a64f256f9868992084dc58753e89bec0a6440f503aa63ee12977cb08c1b3', 'After the root only Misc is permitted, not text, references, CDATA or another root; the empty member has no required root.', [], None),
    ('1', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-037', 'URI': 'not-wf/sa/037.xml', 'SECTIONS': '2.8 [27]'}, '2f9f014fc7607b8f8d7cd7f44c103863292edc0153e1383a76fef044cedad17d', 'After the root only Misc is permitted, not text, references, CDATA or another root; the empty member has no required root.', [], None),
    ('1', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-040', 'URI': 'not-wf/sa/040.xml', 'SECTIONS': '2.8 [27]'}, '6b623ecc899711ff28efca0e4098752453043f584584d0229812123b918bf095', 'After the root only Misc is permitted, not text, references, CDATA or another root; the empty member has no required root.', [], None),
    ('1', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-041', 'URI': 'not-wf/sa/041.xml', 'SECTIONS': '2.8 [27]'}, '11bed820ba895c4114cec9f59c34b93dcd01759bca3002ca917910e06491c0c1', 'After the root only Misc is permitted, not text, references, CDATA or another root; the empty member has no required root.', [], None),
    ('1', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-043', 'URI': 'not-wf/sa/043.xml', 'SECTIONS': '2.8 [27]'}, 'c9343f5a9c421fccf1ea1a28c5a06ff62b3654c5e6cd2f999407bfad1db2cea1', 'After the root only Misc is permitted, not text, references, CDATA or another root; the empty member has no required root.', [], None),
    ('1', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-044', 'URI': 'not-wf/sa/044.xml', 'SECTIONS': '2.8 [27]'}, '221da0dc1adb2cc97e547933739b2b9dbbd818f32272b00396cb857d9a31e0d3', 'After the root only Misc is permitted, not text, references, CDATA or another root; the empty member has no required root.', [], None),
    ('1', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-048', 'URI': 'not-wf/sa/048.xml', 'SECTIONS': '2.8 [27]'}, 'e036dbba1adef700ac1d36f63bbc7c357c23ad1b7934fa0c33b1b0764d0390ce', 'After the root only Misc is permitted, not text, references, CDATA or another root; the empty member has no required root.', [], None),
    ('1', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-050', 'URI': 'not-wf/sa/050.xml', 'SECTIONS': '2.1 [1]'}, 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855', 'After the root only Misc is permitted, not text, references, CDATA or another root; the empty member has no required root.', [], None),
    ('22', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-051', 'URI': 'not-wf/sa/051.xml', 'SECTIONS': '2.7 [18]'}, '8226bd7612afa1aea7173f38f4eedd5a0f71682606a683117b27e45ce5f42b4d', 'CDATA before the root is not prolog Misc, although the local empty CDSect is grammatical.', [], None),
    ('28', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-055', 'URI': 'not-wf/sa/055.xml', 'SECTIONS': '2.8 [28]'}, '041f387f070b87a9e480bc6dc9d42d741162244b0ae43027c9b95dd56f4f8390', 'Doctypedecl is unfinished or contains an SGML comment; instance markup, CDATA and conditional sections are not internal-subset declarations.', [], None),
    ('28', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-056', 'URI': 'not-wf/sa/056.xml', 'SECTIONS': '2.8 [28]'}, '17fb82a6bd44f37efd6ecb7906a15e244aa65a1c43ba5a21d0085d17796643c1', 'Doctypedecl is unfinished or contains an SGML comment; instance markup, CDATA and conditional sections are not internal-subset declarations.', [], None),
    ('28', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-063', 'URI': 'not-wf/sa/063.xml', 'SECTIONS': '2.8 [29]'}, 'a799ae69fc5f71a1b0680defd83894b2a2e6aa17aa2c28003edc981fa14354c9', 'Doctypedecl is unfinished or contains an SGML comment; instance markup, CDATA and conditional sections are not internal-subset declarations.', [], None),
    ('15', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-070', 'URI': 'not-wf/sa/070.xml', 'SECTIONS': '2.5 [16]'}, 'a4961f5d26b5bd6ec00d353a024bc4521ebc24208520aa09d5c71e4d348e188c', 'Comment is unterminated, contains an internal double hyphen, or ends with three hyphens.', [], None),
    ('13', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-085', 'URI': 'not-wf/sa/085.xml', 'SECTIONS': '2.3 [13]'}, '7f6c29bcfc485b1dc020a5b7703c4732213f18d76e1b8a999c3b3538b8e461eb', 'Public identifier contains left square bracket, excluded from PubidChar; the context is a doctype, entity declaration or notation, not character data.', [], None),
    ('13', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-086', 'URI': 'not-wf/sa/086.xml', 'SECTIONS': '2.3 [13]'}, '6646fefa613c23e7c860de0dc4f2753a37545217ffa6f023885d6ba05017de6d', 'Public identifier contains left square bracket, excluded from PubidChar; the context is a doctype, entity declaration or notation, not character data.', [], None),
    ('13', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-087', 'URI': 'not-wf/sa/087.xml', 'SECTIONS': '2.3 [13]'}, 'b742e7665429bcc00efc17926a14f460ae58de371a800862c9642bf67ba4df9a', 'Public identifier contains left square bracket, excluded from PubidChar; the context is a doctype, entity declaration or notation, not character data.', [], None),
    ('10', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-088', 'URI': 'not-wf/sa/088.xml', 'SECTIONS': '2.3 [10]'}, '454db6d13e41e1265aac6a93cba699635654320961592d62d27c12ff9080b812', 'AttValue is unquoted, has mismatched or missing closing quotes, contains literal less-than, or has an incomplete reference; entity replacement quotes do not close the physical literal.', [], None),
    ('9', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-090', 'URI': 'not-wf/sa/090.xml', 'SECTIONS': '2.3 [10]'}, '2279f7dd17247199dc153c543653945af47d12272cc9267580948941fc629803', 'The EntityValue has a grammatical character reference. The entity is referenced in element content, and its replacement text contains a literal less-than inside an attribute, violating AttValue [10]. No entity reference occurs within that attribute value; CleanAttrVals is not the applicable constraint. This is not an EntityValue syntax defect.', [('production', '10', 'production-violated')], None),
    ('24', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-094', 'URI': 'not-wf/sa/094.xml', 'SECTIONS': '2.8 [24]'}, '8a8c294520870a29d1b838da7047204b946a3e469867f34621f6054837d5538a', 'VersionInfo keyword is uppercase or its quote delimiters do not match.', [], None),
    ('23', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-095', 'URI': 'not-wf/sa/095.xml', 'SECTIONS': '2.8 [23]'}, '742acedb4af557c7d67e4924660e8c60fd6980b6296b7a42f6a5a686ef69cfa0', 'XMLDecl has encoding before version, repeated version, an unknown valid pseudo-attribute, or no required VersionInfo.', [], None),
    ('80', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-096', 'URI': 'not-wf/sa/096.xml', 'SECTIONS': '2.9 [32]'}, '2bd983634769daea8e3f5d053047f3eb13296beab0262705ba97f0649512f4ec', 'EncodingDecl lacks the required leading S; historical section 2.9 is not the actual SDDecl role.', [], None),
    ('24', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-097', 'URI': 'not-wf/sa/097.xml', 'SECTIONS': '2.8 [24]'}, '4d584f024fb9f45ad406b09db2afd5982720837c9c4e9bce6f5f3881e873327d', 'VersionInfo keyword is uppercase or its quote delimiters do not match.', [], None),
    ('23', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-098', 'URI': 'not-wf/sa/098.xml', 'SECTIONS': '2.8 [23]'}, '55fbf5ca544dd9cc14984685131bf0200b7916b9db1563281dff0c5caeaf6058', 'XMLDecl has encoding before version, repeated version, an unknown valid pseudo-attribute, or no required VersionInfo.', [], None),
    ('23', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-099', 'URI': 'not-wf/sa/099.xml', 'SECTIONS': '2.8 [23]'}, '69ef681240b1d0cdd0a1e80fd5d9754258375ec3bc0c23b03f8093e292d11dff', 'XMLDecl has encoding before version, repeated version, an unknown valid pseudo-attribute, or no required VersionInfo.', [], None),
    ('32', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-100', 'URI': 'not-wf/sa/100.xml', 'SECTIONS': '2.9 [32]'}, 'e912c96d2bb25cea9fdb104351a36ad024499192b337dd7df366b864d920f611', 'SDDecl permits lowercase yes/no, not uppercase YES.', [], None),
    ('26', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-102', 'URI': 'not-wf/sa/102.xml', 'SECTIONS': '2.8 [26]'}, 'fb4b62a170914a0971cc71cb7a75a25d26880705fe07002472c77610b4222d72', 'VersionNum has trailing space inside the quoted value.', [], None),
    ('22', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-105', 'URI': 'not-wf/sa/105.xml', 'SECTIONS': '2.7 '}, '5bf4a9883416dee4db147700da8b405cd1a0d420e55c62f4b790567bac519e34', 'CDATA before the root is not prolog Misc, although the local empty CDSect is grammatical.', [], None),
    ('28', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-107', 'URI': 'not-wf/sa/107.xml', 'SECTIONS': '2.8 [28]'}, '0a54ee4b5669aad76c35219199c13b771bb6b1afdce96e330a62336c1d20bb66', 'Doctypedecl is unfinished or contains an SGML comment; instance markup, CDATA and conditional sections are not internal-subset declarations.', [], None),
    ('18', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-108', 'URI': 'not-wf/sa/108.xml', 'SECTIONS': '2.7 [19]'}, 'cb72649dda6d248e62f0b8ce736666f520ce47e26bc225d4d282a54f5686fa62', 'CDATA section is unterminated or its opening delimiter is not exact and case-sensitive.', [], None),
    ('18', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-112', 'URI': 'not-wf/sa/112.xml', 'SECTIONS': '2.7 [19]'}, '34a8f760295d9892e40220e0874ba23ddf91471b3ede52ac6f16afc6749edb08', 'CDATA section is unterminated or its opening delimiter is not exact and case-sensitive.', [], None),
    ('9', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-113', 'URI': 'not-wf/sa/113.xml', 'SECTIONS': '2.3 [9]'}, '37c72c1171b4851c42765fb8214547bd1f0c4d3f28b576850efd4a6b64e996b5', 'EntityValue contains a bare ampersand, including the apparent CDATA within the entity literal; CDATA recognition does not bypass EntityValue grammar.', [], None),
    ('9', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-114', 'URI': 'not-wf/sa/114.xml', 'SECTIONS': '2.3 [9]'}, '3aaa28f795bcb52a7266fe3a1240a18576d8cab1e11956dc2b2779ee9a62bcfb', 'EntityValue contains a bare ampersand, including the apparent CDATA within the entity literal; CDATA recognition does not bypass EntityValue grammar.', [], None),
    ('45', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-128', 'URI': 'not-wf/sa/128.xml', 'SECTIONS': '2.7 [18]'}, '32e06f3346f5b9fc0608e154f6f469a2e9c45cba1c20568ffa2e37e9bd971764', 'ELEMENT content specification CDATA is not EMPTY, ANY, Mixed or children; this is an element declaration, not a CDATA section.', [], None),
    ('22', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-147', 'URI': 'not-wf/sa/147.xml', 'SECTIONS': '2.8 [22]'}, '3ea3bd15673be784c8ce7b40c36c85f5431e7814bb49a35b987c153d0885575b', 'XML declaration follows whitespace or a comment and cannot occur after initial Misc.', [], None),
    ('22', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-148', 'URI': 'not-wf/sa/148.xml', 'SECTIONS': '2.8 [22]'}, 'b677a4dc96a7ed579348180a4f6c64381997178e063f16440087c6c044689e76', 'XML declaration follows whitespace or a comment and cannot occur after initial Misc.', [], None),
    ('17', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-149', 'URI': 'not-wf/sa/149.xml', 'SECTIONS': '2.8 [28]'}, 'ba695ba62eb7c9e0abcc2b1c2257a96f91f464100e76080b3034f94b44ca2397', 'Reserved case-insensitive xml target cannot be a PI in the internal subset, after the root or in content; uppercase/mixed-case spellings are not XMLDecl.', [], None),
    ('17', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-151', 'URI': 'not-wf/sa/151.xml', 'SECTIONS': '2.8 [27]'}, '6e7bbe132bca3f46de4d6c7aece0e7d24ea01ab6059de36c90b831873b41f561', 'Reserved case-insensitive xml target cannot be a PI in the internal subset, after the root or in content; uppercase/mixed-case spellings are not XMLDecl.', [], None),
    ('23', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-152', 'URI': 'not-wf/sa/152.xml', 'SECTIONS': '2.8 [22]'}, '35a1de0d440436e98d83383c843fd1ddffd81dfde485cbd0c9f6f41f0c303405', 'XMLDecl has encoding before version, repeated version, an unknown valid pseudo-attribute, or no required VersionInfo.', [], None),
    ('17', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-154', 'URI': 'not-wf/sa/154.xml', 'SECTIONS': '2.8 2.6 [23, 17]'}, 'a0afa21c269a39c3abbd913f9d9962b938e9a5d8476ff5a621b51a0fc390e585', 'Reserved case-insensitive xml target cannot be a PI in the internal subset, after the root or in content; uppercase/mixed-case spellings are not XMLDecl.', [], None),
    ('17', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-155', 'URI': 'not-wf/sa/155.xml', 'SECTIONS': '2.8 2.6 [23, 17]'}, 'ddc108ae93d71884a48a91021cd682a9eae37025071476c9adf8f52607c80b3c', 'Reserved case-insensitive xml target cannot be a PI in the internal subset, after the root or in content; uppercase/mixed-case spellings are not XMLDecl.', [], None),
    ('17', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-156', 'URI': 'not-wf/sa/156.xml', 'SECTIONS': '2.8 2.6 [23, 17]'}, 'e79a090625f431901d2145d44ec9f1e8e3ab36c79173f7e18901507e237316f7', 'Reserved case-insensitive xml target cannot be a PI in the internal subset, after the root or in content; uppercase/mixed-case spellings are not XMLDecl.', [], None),
    ('17', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-157', 'URI': 'not-wf/sa/157.xml', 'SECTIONS': '2.6 [17]'}, 'ce3d7583edb8daeb64e79fdf28e883ab75c8799a363a70ab6ed2838e123c8962', 'Reserved case-insensitive xml target cannot be a PI in the internal subset, after the root or in content; uppercase/mixed-case spellings are not XMLDecl.', [], None),
    ('9', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-159', 'URI': 'not-wf/sa/159.xml', 'SECTIONS': '2.3 [9]'}, '3d632a6a1d2ed3a7a79619efc80185575202eecf619c64f90b0e508b4163310f', 'EntityValue contains a bare ampersand, including the apparent CDATA within the entity literal; CDATA recognition does not bypass EntityValue grammar.', [], None),
    ('9', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-160', 'URI': 'not-wf/sa/160.xml', 'SECTIONS': '2.8'}, '55ab2cfb3f2a554588b00204081b4d78df870482488ef3199e95e39c2a5561fa', 'The PE reference is locally grammatical, but its occurrence inside an internal-subset markup declaration violates PEs in Internal Subset.', [('WFC', 'wfc-PEinInternalSubset', 'constraint-violated')], None),
    ('46', 'production-violated', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-161', 'URI': 'not-wf/sa/161.xml', 'SECTIONS': '2.8'}, '77e3a45c2a7fad713767de8ac494020bdebe05ec0be4ce1df5d1218b562bb543', 'A PE reference cannot occur as a content particle in an internal-subset declaration; PEs in Internal Subset independently prohibits this placement.', [('WFC', 'wfc-PEinInternalSubset', 'constraint-violated')], None),
    ('9', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'not-wf', 'ID': 'not-wf-sa-162', 'URI': 'not-wf/sa/162.xml', 'SECTIONS': '2.8'}, 'f1c3626672aaafe895de678effb4793f2c301cff9ad18489b3fcc54162cde251', 'The PE reference is locally grammatical, but its occurrence inside an internal-subset markup declaration violates PEs in Internal Subset.', [('WFC', 'wfc-PEinInternalSubset', 'constraint-violated')], None),
    ('68', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-008', 'URI': 'valid/sa/008.xml', 'SECTIONS': '2.4 3.1 [43]', 'OUTPUT': 'valid/sa/out/008.xml'}, '5c62d26d2c0988e8a91c127b189cbbf520144a94d3f41061c3480891d7f163c4', 'Predefined entity references in content match EntityRef; their replacement characters are not literal markup in the source.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/008.xml', 'Bytes': 31, 'Sha256': '95576943682f6fadbc254f6884dc4b8f01d2842c081c7478f96f0d2b46da5cfa'}),
    ('66', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-009', 'URI': 'valid/sa/009.xml', 'SECTIONS': '2.3 3.1 [43]', 'OUTPUT': 'valid/sa/out/009.xml'}, 'e5047696f71ca9174f7d18118d915f4fa86adf5685d7cc13d51e218e2fc1b9c6', 'Content character reference matches CharRef and denotes permitted U+0020.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/009.xml', 'Bytes': 12, 'Sha256': '76ec65192d76a7450f77d8df7dbd40326ad553b6c030a5e9e1b9fbaeb71f1898'}),
    ('5', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-013', 'URI': 'valid/sa/013.xml', 'SECTIONS': '2.3 3.1 [13] [40]', 'OUTPUT': 'valid/sa/out/013.xml'}, '42bb8e17e723c9c21967dba49cf03910c898795ab6b30d71ba99c9384b7aa224', 'The attribute Name starts with underscore or an ASCII letter and has only permitted continuation characters.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/013.xml', 'Bytes': 30, 'Sha256': 'b19ccc371233bc0b40a5d94b26ff16b91790eb055cce040ebd1ba55e7b6fef7a'}),
    ('5', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-014', 'URI': 'valid/sa/014.xml', 'SECTIONS': '2.3 3.1 [13] [40]', 'OUTPUT': 'valid/sa/out/014.xml'}, '60ade39bdbba0cff403168c1cd03250a089ff5af5ea7918accab6cebc93b68f3', 'The attribute Name starts with underscore or an ASCII letter and has only permitted continuation characters.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/014.xml', 'Bytes': 43, 'Sha256': '49c162e3474f7ad1f9e6b6ded7f2d917a8592637ba6177a3a468718745319ba5'}),
    ('5', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-015', 'URI': 'valid/sa/015.xml', 'SECTIONS': '2.3 3.1 [13] [40]', 'OUTPUT': 'valid/sa/out/015.xml'}, '5c1c8e2d05d535e05cd62e7b7f24a1a6940b0400e892906e42508a54b844e1b5', 'The attribute Name starts with underscore or an ASCII letter and has only permitted continuation characters.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/015.xml', 'Bytes': 43, 'Sha256': '5b359c42b4e498559fd5309dafbee01c646a3d0401f05ddae8e706d6c48b9ed0'}),
    ('16', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-016', 'URI': 'valid/sa/016.xml', 'SECTIONS': '2.6 3.1 [16] [43]', 'OUTPUT': 'valid/sa/out/016.xml'}, '5d5c7afef797d84876ee6275566f977dd87f1d1bb70be31404928041bf9f837f', 'Actual constructs are PIs with legal targets and delimiters; question marks and apparent markup within PI data are not element syntax. Section 2.11 normalizes physical line endings before grammar.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/016.xml', 'Bytes': 18, 'Sha256': 'bb34b16a5dcbfa2d7b9553cfd81c77d38c621aff73d751f38e312e1049595a84'}),
    ('16', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-017', 'URI': 'valid/sa/017.xml', 'SECTIONS': '2.6 3.1 [16] [43]', 'OUTPUT': 'valid/sa/out/017.xml'}, '6311a96e406f712872e9e92878c421031f5d3a90623ddfcd47d540ee09207be5', 'Actual constructs are PIs with legal targets and delimiters; question marks and apparent markup within PI data are not element syntax. Section 2.11 normalizes physical line endings before grammar.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/017.xml', 'Bytes': 34, 'Sha256': '792da0364b59b5fc8baccd0ee59603c2b861698dbbfeceb8460fb35631bdc99a'}),
    ('18', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-018', 'URI': 'valid/sa/018.xml', 'SECTIONS': '2.7 3.1 [18] [43]', 'OUTPUT': 'valid/sa/out/018.xml'}, '6439222060b97bb670285371dcbd0259c263e01eb2d37a1d766c1c0739f607e2', 'Actual CDSect has exact delimiters; embedded markup, ampersands and extra closing brackets are literal CData until the first closing delimiter.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/018.xml', 'Bytes': 22, 'Sha256': 'b8f9f3c5f7f3442003452390eb8233f2fa48e521dae5db0f33dcd10c2aabda80'}),
    ('18', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-019', 'URI': 'valid/sa/019.xml', 'SECTIONS': '2.7 3.1 [18] [43]', 'OUTPUT': 'valid/sa/out/019.xml'}, '6ad1831b8067fb5d83d42c45d28eaa79466723c216d605b62da9bd4c9abed2d4', 'Actual CDSect has exact delimiters; embedded markup, ampersands and extra closing brackets are literal CData until the first closing delimiter.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/019.xml', 'Bytes': 20, 'Sha256': 'e09f5585ac32dddc8d4d6b3f8865993ec38942a711c45a3b0edb0ebd49c842b9'}),
    ('18', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-020', 'URI': 'valid/sa/020.xml', 'SECTIONS': '2.7 3.1 [18] [43]', 'OUTPUT': 'valid/sa/out/020.xml'}, '2beb1161dc05a7cf01db8b8ce6f0871efac7bc13032bdc67f9fd167033114242', 'Actual CDSect has exact delimiters; embedded markup, ampersands and extra closing brackets are literal CData until the first closing delimiter.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/020.xml', 'Bytes': 26, 'Sha256': '29e55d4e46cf0810ce11be7f7ed11ec81fc42a4a332c1a66d36717a85f2aee7f'}),
    ('15', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-021', 'URI': 'valid/sa/021.xml', 'SECTIONS': '2.5 3.1 [15] [43]', 'OUTPUT': 'valid/sa/out/021.xml'}, '01a764012df5137710c50b64fd2ef99639745eb4f8241301eed107d32aa49fbd', 'Actual comments are grammatical, including a lone hyphen or non-ASCII character; historical section 2.6 labels on comments do not make them PIs.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/021.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('15', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-022', 'URI': 'valid/sa/022.xml', 'SECTIONS': '2.5 3.1 [15] [43]', 'OUTPUT': 'valid/sa/out/022.xml'}, '659bf1542559a4ef7c0aab9eb5dd264771a1c47b65a3a402a5031d437ba71a90', 'Actual comments are grammatical, including a lone hyphen or non-ASCII character; historical section 2.6 labels on comments do not make them PIs.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/022.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('24', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-028', 'URI': 'valid/sa/028.xml', 'SECTIONS': '2.8 [24]', 'OUTPUT': 'valid/sa/out/028.xml'}, 'eaeefc4b25fedefd9e5d26793acc286b99a2dac18d0ba9fcea329c8a73668950', 'VersionInfo uses matching quotes and required version keyword.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/028.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('24', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-029', 'URI': 'valid/sa/029.xml', 'SECTIONS': '2.8 [24]', 'OUTPUT': 'valid/sa/out/029.xml'}, 'f065ac05ca1ef5a93dcbf36c19c9aff46c96066e83fbedaee93b511a6e937667', 'VersionInfo uses matching quotes and required version keyword.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/029.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('25', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-030', 'URI': 'valid/sa/030.xml', 'SECTIONS': '2.8 [25]', 'OUTPUT': 'valid/sa/out/030.xml'}, '638ed2e7c94c16be6cade75db70de2f4618ab5be54b9addc1c05de5333b1c5f8', 'Eq permits spaces around equals.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/030.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('32', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-032', 'URI': 'valid/sa/032.xml', 'SECTIONS': '2.9 [32]', 'OUTPUT': 'valid/sa/out/032.xml'}, '36c49a8703c7af80911ea0cb9eaf11ce1993a947f7065113a5f3c32da6d79dd8', 'The standalone declaration uses legal quoted lowercase yes; all declarations are internal.', [('VC', 'vc-check-rmd', 'constraint-satisfied')], {'Member': 'xmlconf/xmltest/valid/sa/out/032.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('23', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-033', 'URI': 'valid/sa/033.xml', 'SECTIONS': '2.8 [23]', 'OUTPUT': 'valid/sa/out/033.xml'}, '7bc622d8ec30ad6d355e86e5d659b6f79667fc8930b72fc47d2189b36f406706', 'XMLDecl has VersionInfo, EncodingDecl and SDDecl in required order.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/033.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('16', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-036', 'URI': 'valid/sa/036.xml', 'SECTIONS': '2.6 [16]', 'OUTPUT': 'valid/sa/out/036.xml'}, 'b9615b3ec8721713991c6023835170261c6c502541d79997583cdee7a8159eb0', 'Actual constructs are PIs with legal targets and delimiters; question marks and apparent markup within PI data are not element syntax. Section 2.11 normalizes physical line endings before grammar.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/036.xml', 'Bytes': 22, 'Sha256': 'a360e4a9d78f121e9f8b25c1fcf7c80421d3ca66108e6d747c24fa5d04f8959a'}),
    ('16', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-017a', 'URI': 'valid/sa/017a.xml', 'SECTIONS': '2.6 3.1 [16] [43]', 'OUTPUT': 'valid/sa/out/017a.xml'}, '1375db21a661bfd9378c6a4681059f54b59f7d31763d828c0c97a5fd4015f9c0', 'Actual constructs are PIs with legal targets and delimiters; question marks and apparent markup within PI data are not element syntax. Section 2.11 normalizes physical line endings before grammar.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/017a.xml', 'Bytes': 34, 'Sha256': 'ccc1be099721328e8da504b8f4773a8c987c8e06f383a6da444143b3f9882fd3'}),
    ('15', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-037', 'URI': 'valid/sa/037.xml', 'SECTIONS': '2.6 [15]', 'OUTPUT': 'valid/sa/out/037.xml'}, '834ea27def0e2064c22647ab023b856066758b981149ebdb090dc46449752b17', 'Actual comments are grammatical, including a lone hyphen or non-ASCII character; historical section 2.6 labels on comments do not make them PIs.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/037.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('15', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-038', 'URI': 'valid/sa/038.xml', 'SECTIONS': '2.6 [15]', 'OUTPUT': 'valid/sa/out/038.xml'}, 'e8014f2fcffb8d119d969301543349cf0458f5503fc01fce5d5063a892837d0a', 'Actual comments are grammatical, including a lone hyphen or non-ASCII character; historical section 2.6 labels on comments do not make them PIs.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/038.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('16', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-039', 'URI': 'valid/sa/039.xml', 'SECTIONS': '2.6 [16]', 'OUTPUT': 'valid/sa/out/039.xml'}, 'f0872edf0fbc09eb88b232d98d6630e8fb5520ffa01489c86ba7e2e0e9fded54', 'Actual constructs are PIs with legal targets and delimiters; question marks and apparent markup within PI data are not element syntax. Section 2.11 normalizes physical line endings before grammar.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/039.xml', 'Bytes': 22, 'Sha256': 'c0cda2fe1b5693ff87de19a5f278dc08d715f475b7d38b1f0791d113be4ec824'}),
    ('14', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-048', 'URI': 'valid/sa/048.xml', 'SECTIONS': '2.4 3.1 [14] [43]', 'OUTPUT': 'valid/sa/out/048.xml'}, 'e7a5032d7c046a15d7705d85c86bb5d5553c224be78532c55d7d3796f2ebc5d8', 'A lone closing square bracket is legal CharData; only the full CDATA closing delimiter is excluded.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/048.xml', 'Bytes': 12, 'Sha256': 'da3e052d8a393b7cbb421d2b04bd7a3211b1227d283e74117acfc037189f10af'}),
    ('16', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-055', 'URI': 'valid/sa/055.xml', 'SECTIONS': '2.6 2.10 [16]', 'OUTPUT': 'valid/sa/out/055.xml'}, '8f41394ffe59a06c8d847172384bd660cfe1154f7883e4937c30e0daceb4f8d5', 'Actual constructs are PIs with legal targets and delimiters; question marks and apparent markup within PI data are not element syntax. Section 2.11 normalizes physical line endings before grammar.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/055.xml', 'Bytes': 22, 'Sha256': 'c0cda2fe1b5693ff87de19a5f278dc08d715f475b7d38b1f0791d113be4ec824'}),
    ('5', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-063', 'URI': 'valid/sa/063.xml', 'SECTIONS': '2.3 [5]', 'OUTPUT': 'valid/sa/out/063.xml'}, '803057ec644235189072d9481866fc3c7cb31063df6c86e156bd13bf2c5283f7', 'Thai element and doctype Names have Fifth Edition NameStartChar/NameChar scalars. This is direct Name grammar, not historical language-range classification.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/063.xml', 'Bytes': 35, 'Sha256': 'a552b2e6860bdf01185ca29d45fdba8ee80fdd03e3ffb038c2d46ded0e379fec'}),
    ('43', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-084', 'URI': 'valid/sa/084.xml', 'SECTIONS': '2.10', 'OUTPUT': 'valid/sa/out/084.xml'}, '058be2e142fd46834c9c0ff7bf92cb8777f5c3f3352141031044f9b118e94f69', 'Empty or whitespace-bearing content is grammatical. Section 2.10 whitespace handling and section 2.11 line-end normalization are prose, not a distinct production or a validation verdict.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/084.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('43', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-092', 'URI': 'valid/sa/092.xml', 'SECTIONS': '2.3 2.10', 'OUTPUT': 'valid/sa/out/092.xml'}, '10b404e2ea901fdbf8e781574ce2548fd5c1e15fe6d3b08ec1ecd332bd02dfb1', 'Empty or whitespace-bearing content is grammatical. Section 2.10 whitespace handling and section 2.11 line-end normalization are prose, not a distinct production or a validation verdict.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/092.xml', 'Bytes': 65, 'Sha256': '94e2ac53f37385da562eba86a67ea2dd04e26e97b73bfd4e2e3b9deb775cb2f4'}),
    ('43', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-093', 'URI': 'valid/sa/093.xml', 'SECTIONS': '2.10', 'OUTPUT': 'valid/sa/out/093.xml'}, 'd938723bbd2a2e74f948a0a23d9b9fe3f84238e755add1c054bd914ed8b224b3', 'Empty or whitespace-bearing content is grammatical. Section 2.10 whitespace handling and section 2.11 line-end normalization are prose, not a distinct production or a validation verdict.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/093.xml', 'Bytes': 26, 'Sha256': 'cb79269e53eb262a16a8daba8ac29df80de92fe66e36d257e324b0c383da8352'}),
    ('10', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-094', 'OUTPUT': 'valid/sa/out/094.xml', 'URI': 'valid/sa/094.xml', 'SECTIONS': '2.8'}, 'cd2e61b3b0b74c18d8cf1511dcd69bb755cd56a6625c97663695c3f7111fc960', 'The default AttValue contains percent-delimited text literally: PE references are not recognized in attribute values.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/094.xml', 'Bytes': 20, 'Sha256': '3cc28026c5f369166f9c1846a5808f85807a0854afc3226850de0b9f3f52df37'}),
    ('16', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-098', 'URI': 'valid/sa/098.xml', 'SECTIONS': '2.6 2.10 [16]', 'OUTPUT': 'valid/sa/out/098.xml'}, 'de0ba1d0bc800c1eae71b453007a59e41a2bc65a43b781c8b9e7a4eac126ede7', 'Actual constructs are PIs with legal targets and delimiters; question marks and apparent markup within PI data are not element syntax. Section 2.11 normalizes physical line endings before grammar.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/098.xml', 'Bytes': 21, 'Sha256': '42711d3331a25ef7198335819515307eb36f66b89f9bda4ffa9194a36837c4c0'}),
    ('12', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-100', 'URI': 'valid/sa/100.xml', 'SECTIONS': '2.3 [12]', 'OUTPUT': 'valid/sa/out/100.xml'}, '483aedb0f1f6c5862f2e2e57e3ed60fe49d66fb3d3c516c4c3892a222ddf4930', 'The quoted public identifier uses permitted PubidChar punctuation; the external entity is declared but never referenced.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/100.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
    ('10', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-109', 'URI': 'valid/sa/109.xml', 'SECTIONS': '2.3 3.1 [10][40][41]', 'OUTPUT': 'valid/sa/out/109.xml'}, '9279d07cd2ab2d8d79834205255327ec09096a005c8cecc8fbd7329f7281ee57', 'The explicitly empty quoted attribute value matches AttValue.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/109.xml', 'Bytes': 16, 'Sha256': '26f47620270a6c5468ae8311a254a55765cf11868206f2b4f0b1796942568c52'}),
    ('18', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-114', 'URI': 'valid/sa/114.xml', 'SECTIONS': '2.7 [20]', 'OUTPUT': 'valid/sa/out/114.xml'}, '90bf2a83c85d898c2fa631aea149a44dd8621feeb37dfaea4e2a30a2fbc7488d', 'Actual CDSect has exact delimiters; embedded markup, ampersands and extra closing brackets are literal CData until the first closing delimiter.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/114.xml', 'Bytes': 20, 'Sha256': '02dd328ba3266ef0d2d17576a45fbbaf888b358f53fa035744dc576f43fa9e9f'}),
    ('15', 'production-satisfied', {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', 'TYPE': 'valid', 'ID': 'valid-sa-119', 'URI': 'valid/sa/119.xml', 'SECTIONS': '2.5', 'OUTPUT': 'valid/sa/out/119.xml'}, '5dd41a8b2a65321be72282e811e04279590ba189c3ec6f0893e522928072c9cc', 'Actual comments are grammatical, including a lone hyphen or non-ASCII character; historical section 2.6 labels on comments do not make them PIs.', [], {'Member': 'xmlconf/xmltest/valid/sa/out/119.xml', 'Bytes': 11, 'Sha256': 'cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191'}),
):
    rationale = detail + (' Original bytes decode strictly as UTF-8 before grammar assessment.'
        ' Historical TYPE/SECTIONS remain unchanged; grammar satisfaction is local, not document acceptance.'
        ' Section 2.10/2.11 prose and optional language/whitespace behavior receive no execution credit.'
        ' Required companions are explicitly empty; unreferenced external declarations and notation identifiers are inert.'
        ' Selected OUTPUT is pinned independently, not compared or executed.'
        ' No parsing, validation, retrieval, diagnostic-order or runtime claim.')
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/xmltest/' + attrs['URI'],
        'Catalog': 'xmlconf/xmltest/xmltest.xml', 'CatalogAttributes': attrs,
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': expectation, 'Rationale': rationale, 'RequiredCompanions': [],
        'HistoricalOutput': output,
        'AdditionalRules': [{'Kind': kind, 'Key': rule, 'Expectation': result,
                             'Rationale': rationale} for kind, rule, result in additional]
    }

# Remaining XMLTEST chapters 3/4: exact original catalog selections, not inferred citations.
for key, expectation, attrs, sha, detail, additional, output in (
    ["41","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-001","URI":"not-wf/sa/001.xml","SECTIONS":"3.1 [41]"},"91449388ec72aaf02b1a115d1f07cc560fe22e0a5e0de22dc791e77cf1a6d7ee","Question mark cannot start Attribute Name in the unfinished doc start-tag.",[],None],
    ["41","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-011","URI":"not-wf/sa/011.xml","SECTIONS":"3.1 [41]"},"a88bd529322629a7bf5be13142c8a2b825625ff9553cab5041c6d212b004e107","a1 lacks Eq and AttValue.",[],None],
    ["41","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-015","URI":"not-wf/sa/015.xml","SECTIONS":"3.1 [41]"},"131f99b3d018985761dadbdfa542ab877add0f4efbb49f9226b18eee6698b732","a1= lacks quoted AttValue.",[],None],
    ["40","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-016","URI":"not-wf/sa/016.xml","SECTIONS":"3.1 [41]"},"be63311123e445ecfa88e981d1291717500d690b7978e1b2ce85fcb20f1c27ba","After a1=\"v1\", the bare quoted v2 cannot start another Attribute.",[],None],
    ["42","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-019","URI":"not-wf/sa/019.xml","SECTIONS":"3.1 [42]"},"2a38c016e93ee4ad577360cab48456a0d65628e42aca79f94f97e065be629dcc","End-tag lacks Name.",[],None],
    ["43","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-035","URI":"not-wf/sa/035.xml","SECTIONS":"3.1 [43]"},"85e756c57beeee253a9e146031f5d69af1d2c7c66985a665866e76f2586cb138","Literal < followed by space cannot begin an element or any other content alternative.",[],None],
    ["40","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-038","URI":"not-wf/sa/038.xml","SECTIONS":"3.1"},"2b8d412cd795f941c904cc6893c95f92e6f83f92edcd33f2c95611af6b776456","Repeated raw x attributes satisfy lexical start-tag syntax but violate Unique Att Spec.",[["WFC","uniqattspec","constraint-violated",False]],None],
    ["42","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-042","URI":"not-wf/sa/042.xml","SECTIONS":"3.1 [42]"},"e4e491b4e5fb99d3dbfa7bccb76b834fc51b9d83d2bd17f1ad59fdc385ee2ca5","Trailing </doc/> has forbidden slash before >; the preceding empty root does not repair it.",[],None],
    ["44","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-045","URI":"not-wf/sa/045.xml","SECTIONS":"3.1 [44]"},"7be4a3d05e50ccf1f5dd07a57bd84dea1405ff4fcec8180db5c5165b96431b1e","The a empty-element opener never completes />.",[],None],
    ["40","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-046","URI":"not-wf/sa/046.xml","SECTIONS":"3.1 [40]"},"efbcccba373e8a5c19a347aec37a8c1f710b003943919f7689a03be4d0dbff88","After a the slash is followed by < rather than >; no complete STag or EmptyElemTag exists.",[],None],
    ["44","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-047","URI":"not-wf/sa/047.xml","SECTIONS":"3.1 [44]"},"d708fc5498449473ed10360dbdb8a402b221d6fc5c147f18ad1fca28712d05b9","Space separates / from >; exact /> is required.",[],None],
    ["43","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-049","URI":"not-wf/sa/049.xml","SECTIONS":"3.1 [40]"},"0d327f715f4a8c8b3132702148d1f9d0987df39ce4b7b33a31480c599fe223ba","CDATA sections are complete, but the second </a> has no corresponding open a; it cannot be content in doc.",[],None],
    ["75","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-054","URI":"not-wf/sa/054.xml","SECTIONS":"4.2.2 [75]"},"d5251908dc58a7f48bf8f36ef5db4f1b132d339a608d9edb02d219fb41723206","PUBLIC in an external entity declaration requires a system literal after the public literal.",[],None],
    ["71","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-057","URI":"not-wf/sa/057.xml","SECTIONS":"3.2 [45]"},"8ecf9d6ea85a8a30b94f82f7f29f06ac69bab9132bc25d7af91df67e7111a6d3","SGML-style trailing comment is not permitted between EntityDef and >; this is an entity declaration, not elementdecl.",[],None],
    ["59","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-058","URI":"not-wf/sa/058.xml","SECTIONS":"3.3.1 [54]"},"b6a15e41f7bb3e638e8c0b9f82b1b4d01de87846f522d83642eef854a3a1588f","Enumeration separates Nmtokens by |, not comma.",[],None],
    ["60","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-059","URI":"not-wf/sa/059.xml","SECTIONS":"3.3.1 [59]"},"cfdc9e4d4bb5d1ce836d3eec62ed7f87a723b241c3c705d2a5eb28f8474a61d4","Bare v1 is not quoted AttValue or another DefaultDecl alternative.",[],None],
    ["56","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-060","URI":"not-wf/sa/060.xml","SECTIONS":"3.3.1 [56]"},"5bc4d10b24f9f1a3f4198ab81d499a48ba9b62e5feda1529f5802a06c511c633","NAME is not a TokenizedType keyword.",[],None],
    ["75","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-061","URI":"not-wf/sa/061.xml","SECTIONS":"4.2.2 [75]"},"e24d141fabac850b6541e31f357b39a3dacdb823654da4f1b9aa59bd96890485","Required S is absent between public and system literals.",[],None],
    ["71","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-062","URI":"not-wf/sa/062.xml","SECTIONS":"4.2 [71]"},"a311cc01cf9e109ceda6831cd40f4eb94db90113fb1b03d3313f8d3be8e4fc47","Required S is absent between entity Name foo and EntityDef.",[],None],
    ["53","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-064","URI":"not-wf/sa/064.xml","SECTIONS":"3.3 [53]"},"5892d5e28cf6e3ce867db7e7e7dbf03ed539ab675527be0e9c81adbdd424eb8a","Required S is absent between CDATA AttType and DefaultDecl.",[],None],
    ["53","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-065","URI":"not-wf/sa/065.xml","SECTIONS":"3.3 [53]"},"1ec06f10b1d4a3d8eefe14fbc8b2596f18968e667a2abf1eaeefd6f5cfcb1c6d","Required S is absent between attribute Name a1 and AttType.",[],None],
    ["53","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-066","URI":"not-wf/sa/066.xml","SECTIONS":"3.3 [52]"},"f8bf26bf2fccd6a1ab2aec0906b484bbc0ab7328d402bdbee687e8f4d458f6be","Required S is absent between enumeration AttType and #IMPLIED.",[],None],
    ["53","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-067","URI":"not-wf/sa/067.xml","SECTIONS":"3.3 [53]"},"844c7a8e9189ba285519665145b79eeabf89addb2aab12df9da93f3da12226ac","Required S is absent between enumeration AttType and quoted default.",[],None],
    ["58","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-068","URI":"not-wf/sa/068.xml","SECTIONS":"3.3.1 [58]"},"d3426399b542ec46d4b25d86ef3100139a95ce37aa322c288478e2c4f08919f7","Required S is absent between NOTATION and (.",[],None],
    ["76","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-069","URI":"not-wf/sa/069.xml","SECTIONS":"4.2.2 [76]"},"a9731f01a97bf6728906f1b410443696e7a0252eeb01f39246a60f7ae941f9f6","NDATA lacks its initial required S after the system literal.",[],None],
    ["72","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-089","URI":"not-wf/sa/089.xml","SECTIONS":"4.2 [74]"},"4a7c9cc90ead08e8fd9df75dcce7c8962c625d55d3ae70eb360b6c3d7cac9e4b","ExternalID is a legal PEDef, but trailing NDATA is not allowed in PEDecl.",[["production","74","production-satisfied",False]],None],
    ["72","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-091","URI":"not-wf/sa/091.xml","SECTIONS":"4.2 [74]"},"1fcf9c2657e99044cb68a4a9320d6036204b189385ccb0038f0bc3efd8cc9765","Declaring notation n does not permit trailing NDATA in PEDecl; PEDef ExternalID is complete.",[["production","74","production-satisfied",False]],None],
    ["41","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-092","URI":"not-wf/sa/092.xml","SECTIONS":"4.5"},"cfedec737621628ea4fbd2b0d0808273633695f0bbe96d224d066d61a9bd3d09","Entity-value character-reference processing produces a bare ampersand inside the replacement element attribute; reparsing that attribute cannot complete Reference.",[],None],
    ["81","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-101","URI":"not-wf/sa/101.xml","SECTIONS":"4.3.3 [81]"},"434f5d214fbbb91d6622ffc9958bec721654818f2a28efaaad97e6e6a0755491","Encoding name starts with space rather than [A-Za-z].",[],None],
    ["1","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-106","URI":"not-wf/sa/106.xml","SECTIONS":"4.2"},"f98c6736f58b680fd5699e98d25f2d41b9a317b5326405d535b8d14a76452e3c","Character reference before root is not prolog Misc; a reference is not permitted to manufacture prolog whitespace.",[],None],
    ["1","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-109","URI":"not-wf/sa/109.xml","SECTIONS":"4.2 [70]"},"4f34e04ac9b5f8b4fff041b9894624620aebc2adc5cbfc53d642f11045e0c96b","An entity reference cannot supply the document root syntactically; [1] requires element directly after prolog.",[],None],
    ["40","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-111","URI":"not-wf/sa/111.xml","SECTIONS":"3.1 [43]"},"681d99a60916a51f437b06fc5700fd65e012ff56621ce08daccdeb8e752d8786","Entity reference occurs in a start-tag where only S Attribute or closing > is permitted; replacement cannot manufacture attributes.",[],None],
    ["10","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-115","URI":"not-wf/sa/115.xml","SECTIONS":"4.5"},"f8f8d7cf8161b0ece499dd41dd1e7857a47ed3090e46b070f17d37a98d6c3230","Reference e is in an attribute, but its replacement is a bare ampersand, not a complete Reference when included.",[],None],
    ["43","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-120","URI":"not-wf/sa/120.xml","SECTIONS":"4.5"},"56e181d7d7e515a941b1246c947ac20f9020b9dad49ef84824f15b49776d9e5a","Entity replacement contributes a bare ampersand to content, not a complete Reference.",[],None],
    ["50","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-122","URI":"not-wf/sa/122.xml","SECTIONS":"3.2.1 [47]"},"d0f6bdc612e1de8824da322f39dada29147273e3352a4830009bbb43cc372015","One group mixes comma and | separators; nested (b) does not legalize that mixture.",[],None],
    ["45","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-123","URI":"not-wf/sa/123.xml","SECTIONS":"3.2.1 [48]"},"efc8e2f7e680baf51c8b9ac1a897c33f96c9ed791ca21902fabd4a85c2f8dc9f","An extra closing parenthesis remains after the complete children expression.",[],None],
    ["51","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-124","URI":"not-wf/sa/124.xml","SECTIONS":"3.2.2 [51]"},"5e9e3e1cd7413123d88bb0d7b74f42c52980fdaab0357e9464c6d324b215fdba","Mixed must begin with #PCDATA, not doc.",[],None],
    ["46","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-125","URI":"not-wf/sa/125.xml","SECTIONS":"3.2.2 [51]"},"31f10f8b9dde878949faded40cb403083ffd28dc71aded9749717d12aa9db15e","Nested (#PCDATA) cannot be a children cp or a top-level Mixed with an extra pair of parentheses.",[],None],
    ["51","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-126","URI":"not-wf/sa/126.xml","SECTIONS":"3.2.2 [51]"},"b76403db3e93d19581b677e2bc0030d6eb013985896cd5ca554fbbb0545b39d4","(#PCDATA)+ is not a Mixed alternative.",[],None],
    ["51","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-127","URI":"not-wf/sa/127.xml","SECTIONS":"3.2.2 [51]"},"2d459e72e906fd081e3e6f52fd210f2fb9a8fa75204f3c49e9bd84dafb16074c","(#PCDATA)? is not a Mixed alternative.",[],None],
    ["45","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-129","URI":"not-wf/sa/129.xml","SECTIONS":"3.2 [45]"},"de19075c949bf1d5a775b065bd063c9328134d66f16c432d837aaae13323dc4b","SGML minimization indicators - - are not contentspec.",[],None],
    ["45","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-130","URI":"not-wf/sa/130.xml","SECTIONS":"3.2 [45]"},"f2980871ea3d5331ffc5a3429e742c60baf776e177b1783066d3ea0ce221ff36","SGML inclusion +(foo) is forbidden after contentspec.",[],None],
    ["45","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-131","URI":"not-wf/sa/131.xml","SECTIONS":"3.2 [45]"},"3ada139440fae4f809ee0446cfc06ee5ed652b392d30458967c41f0d8165c784","SGML exclusion -(foo) is forbidden after contentspec.",[],None],
    ["50","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-132","URI":"not-wf/sa/132.xml","SECTIONS":"3.2.1 [50]"},"54e6c1c974c84ca80a070c4a34c9ade78a190faa3cecadf732a28953fdf922f0","The inner d group mixes comma and | at the same grouping level.",[],None],
    ["48","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-133","URI":"not-wf/sa/133.xml","SECTIONS":"3.2.1"},"463e2e90a4693f71368c7042a2ce91573c4a8655a023df6ac6e4542b29dfc61e","S is not allowed between Name a and its occurrence indicator *.",[],None],
    ["47","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-134","URI":"not-wf/sa/134.xml","SECTIONS":"3.2.1"},"5dd6d47fe20457b785b7e6b27652b50724358f3b9b74ba7328422061ee90e672","S is not allowed between the closing group and occurrence indicator *.",[],None],
    ["47","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-135","URI":"not-wf/sa/135.xml","SECTIONS":"3.2.1 [47]"},"af4ebd28765faaa0b6001b896927b4c2852cf66176375a2f68d83f5672eee4ac","SGML & connector is neither choice nor seq.",[],None],
    ["45","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-136","URI":"not-wf/sa/136.xml","SECTIONS":"3.2 [45]"},"eb549822edc8cf5a0c333d34241e1c9c22cf225760bf91935e5a4e2d58ac20bd","SGML minimization indicators O O are not contentspec.",[],None],
    ["45","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-137","URI":"not-wf/sa/137.xml","SECTIONS":"3.2 [45]"},"e1f9bce8471584e3dcb1393861e3fedb31669c7715bca7fd53883caeccb66f35","Required S is absent between element Name doc and contentspec.",[],None],
    ["48","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-138","URI":"not-wf/sa/138.xml","SECTIONS":"3.2.1 [48]"},"2e2fb1e50bab56c14af2226ea1dca6ea2278265b68b089dc19a2028e96259e13","A cp permits one occurrence indicator, not *?.",[],None],
    ["46","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-139","URI":"not-wf/sa/139.xml","SECTIONS":"3.2.1 [46]"},"e7fbc30432c84dc996a08e562ece16eb349d38037e1b6a5a7996cd26019d6d1d","Empty parentheses are neither children nor Mixed.",[],None],
    ["17","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-150","URI":"not-wf/sa/150.xml","SECTIONS":"3.1 [43]"},"f29397655bfa9b064f32b715015fd95de9377b7f0281c790e7b9171091e33221","The target xml is reserved case-insensitively; an XML declaration is not permitted in element content.",[],None],
    ["52","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-158","URI":"not-wf/sa/158.xml","SECTIONS":"3.3 [52]"},"563f5757f7c7d6d5f86a715615a377e8e4a0e14192ab0bc9d14f99f344940006","ATTLIST requires Name, not #NOTATION.",[],None],
    ["72","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-165","URI":"not-wf/sa/165.xml","SECTIONS":"4.2 [72]"},"620305d1def135c30e5c8d084a74263cab9ea12c532975eb97cb12acafa1c869","Required S is absent between <!ENTITY and %.",[],None],
    ["10","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-178","URI":"not-wf/sa/178.xml","SECTIONS":"3.1 [41]"},"42a952880dd53a582ead3e4c29ca68307f3ff22c72d4af3f24e6dc4eccf01f06","The character reference for quote does not terminate the physical attribute literal; no closing quote exists.",[],None],
    ["51","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-183","URI":"not-wf/sa/183.xml","SECTIONS":"3.2.2 [51]"},"c9b872432b56f7d619d5a42a9e0813f7709870b02f6128f637cc1b703ff2fd6a","Mixed permits bare Names after |, not foo*.",[],None],
    ["51","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-184","URI":"not-wf/sa/184.xml","SECTIONS":"3.2.2 [51]"},"d73f244d4d583de42b56aaf286fd438a884adcac942de65f5c4ee13c0766bf5b","Mixed permits bare Names after |, not parenthesized (foo).",[],None],
    ["44","production-violated",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"not-wf","ID":"not-wf-sa-186","URI":"not-wf/sa/186.xml","SECTIONS":"3.1 [44]"},"850246c7ae022419a39ec51b0b6d9011f2fc89ad8a923bde5a2160f3cfc84287","Required S is absent between the two Attribute occurrences.",[],None],
    ["51","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-001","URI":"valid/sa/001.xml","SECTIONS":"3.2.2 [51]","OUTPUT":"valid/sa/out/001.xml"},"de65b0aef0514bd49ec2b2a415b0cc77c5af509ae0292111bb539f008a71fa0b","(#PCDATA) is legal text-only Mixed.",[],{"Member":"xmlconf/xmltest/valid/sa/out/001.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["40","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-002","URI":"valid/sa/002.xml","SECTIONS":"3.1 [40]","OUTPUT":"valid/sa/out/002.xml"},"9c8cd4004b4e99d7e0349198eff6b5788898d518a72e945690efa3aabb57e3c6","Optional S before > is present.",[],{"Member":"xmlconf/xmltest/valid/sa/out/002.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["42","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-003","URI":"valid/sa/003.xml","SECTIONS":"3.1 [42]","OUTPUT":"valid/sa/out/003.xml"},"3aee4bc3cda28b648b590c705ce19b4291ddcd4382d3249d420b98e9fb95dc8b","Optional S before end-tag > is present.",[],{"Member":"xmlconf/xmltest/valid/sa/out/003.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["41","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-004","URI":"valid/sa/004.xml","SECTIONS":"3.1 [41]","OUTPUT":"valid/sa/out/004.xml"},"57b2bc145c55e8774a08f7182456d140edc93f5126c9b0707a352afdf2dac3e0","Named attribute has Eq and double-quoted value.",[],{"Member":"xmlconf/xmltest/valid/sa/out/004.xml","Bytes":19,"Sha256":"47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078"}],
    ["40","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-005","URI":"valid/sa/005.xml","SECTIONS":"3.1 [40]","OUTPUT":"valid/sa/out/005.xml"},"8a50abecf1bd203df4bf3f8d54db5be292570280447eb2e38e496e80a56ecd6d","Whitespace on both sides of Eq is permitted.",[],{"Member":"xmlconf/xmltest/valid/sa/out/005.xml","Bytes":19,"Sha256":"47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078"}],
    ["41","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-006","URI":"valid/sa/006.xml","SECTIONS":"3.1 [41]","OUTPUT":"valid/sa/out/006.xml"},"d146d572ed53098a54497dc1bfd3600ccaf8a0471e35638f2328a938897d38aa","Single-quoted AttValue is permitted.",[],{"Member":"xmlconf/xmltest/valid/sa/out/006.xml","Bytes":19,"Sha256":"47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-007","URI":"valid/sa/007.xml","SECTIONS":"3.1 4.6 [43]","OUTPUT":"valid/sa/out/007.xml"},"7c6096f8ca3c6c9772343a0d10f6881f8fd77d4a00370444966521edc09875b6","Character reference is permitted in content and yields space.",[],{"Member":"xmlconf/xmltest/valid/sa/out/007.xml","Bytes":12,"Sha256":"76ec65192d76a7450f77d8df7dbd40326ad553b6c030a5e9e1b9fbaeb71f1898"}],
    ["40","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-010","URI":"valid/sa/010.xml","SECTIONS":"3.1 [40]","OUTPUT":"valid/sa/out/010.xml"},"e652841c04130c91b891128f80357f485ff84a352a6c460c16d6a6a833b1e5b5","S after the quoted attribute before > is permitted.",[],{"Member":"xmlconf/xmltest/valid/sa/out/010.xml","Bytes":19,"Sha256":"47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078"}],
    ["40","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-011","URI":"valid/sa/011.xml","SECTIONS":"3.1 [40]","OUTPUT":"valid/sa/out/011.xml"},"a95c220cf496c17bba8d575c052a7d12a87930a01b9e2c503b74bf71eed3667c","Two Attributes are separated by required S.",[],{"Member":"xmlconf/xmltest/valid/sa/out/011.xml","Bytes":27,"Sha256":"00a30838cbec6898163f140c7d97705096dc47acbf585f7d68e6832889378f39"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-023","URI":"valid/sa/023.xml","SECTIONS":"3.1 [43]","OUTPUT":"valid/sa/out/023.xml"},"588b9c8c22a7ec4e57df0c33038741c0840188abd12908598a9f2bca04c3a0c1","Declared internal entity contributes empty replacement content.",[],{"Member":"xmlconf/xmltest/valid/sa/out/023.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-024","URI":"valid/sa/024.xml","SECTIONS":"3.1 4.1 [43] [66]","OUTPUT":"valid/sa/out/024.xml"},"c534544b78396cd6295c3f07c60f514d3d38300765d97e5d6f0696d99333cf3c","Entity-value character-reference processing supplies literal < in replacement text; content inclusion parses a complete foo element, not an attribute reference.",[],{"Member":"xmlconf/xmltest/valid/sa/out/024.xml","Bytes":22,"Sha256":"7c6dd9e0b53ca5aa88c9cb0fb1fd7350f02fbaca88a20553b4b2a511e43b8d1a"}],
    ["46","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-025","URI":"valid/sa/025.xml","SECTIONS":"3.2 [46]","OUTPUT":"valid/sa/out/025.xml"},"78c006b0d433e2a0569c2b4ce107ecb34e889990373f00cb4e01cc60a47b4751","doc uses children (foo*), while foo uses Mixed (#PCDATA).",[],{"Member":"xmlconf/xmltest/valid/sa/out/025.xml","Bytes":33,"Sha256":"81693fc792549f59ed197ce1b8e2525228dff5f1b87d882d0948f55927871fcb"}],
    ["46","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-026","URI":"valid/sa/026.xml","SECTIONS":"3.2 [46]","OUTPUT":"valid/sa/out/026.xml"},"99b601d95e6e34b4bcca33113e26c071f3e66e8e96e6e215fdea37fc0fdb9b96","doc uses children (foo*), while foo uses EMPTY.",[],{"Member":"xmlconf/xmltest/valid/sa/out/026.xml","Bytes":33,"Sha256":"81693fc792549f59ed197ce1b8e2525228dff5f1b87d882d0948f55927871fcb"}],
    ["46","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-027","URI":"valid/sa/027.xml","SECTIONS":"3.2 [46]","OUTPUT":"valid/sa/out/027.xml"},"14da9e85d5ba172b4ca028cacced01cbfa53e7ba31f836858f2eb582a75873bf","doc uses children (foo*), while foo uses ANY.",[],{"Member":"xmlconf/xmltest/valid/sa/out/027.xml","Bytes":33,"Sha256":"81693fc792549f59ed197ce1b8e2525228dff5f1b87d882d0948f55927871fcb"}],
    ["80","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-031","URI":"valid/sa/031.xml","SECTIONS":"4.3.3 [80]","OUTPUT":"valid/sa/out/031.xml"},"0536c402ad6a42696fa7fa07b8a3dbff2e9c9799f1b256aa9f007c823b1b5d6f","UTF-8 encoding declaration has Eq, quoted EncName and required leading S.",[],{"Member":"xmlconf/xmltest/valid/sa/out/031.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["44","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-034","URI":"valid/sa/034.xml","SECTIONS":"3.1 [44]","OUTPUT":"valid/sa/out/034.xml"},"312b9e78da071dd45f106427f3f86a8f2660195f9d6fc6d0a5109ea879618b84","Empty-element tag has exact />.",[],{"Member":"xmlconf/xmltest/valid/sa/out/034.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["44","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-035","URI":"valid/sa/035.xml","SECTIONS":"3.1 [44]","OUTPUT":"valid/sa/out/035.xml"},"be76c2fc1b113467534f74c23d4f2d533d1547ccf9229bff5b20f56914bc6a02","S before /> is permitted.",[],{"Member":"xmlconf/xmltest/valid/sa/out/035.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["54","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-040","URI":"valid/sa/040.xml","SECTIONS":"3.3 3.3.1 [52] [54]","OUTPUT":"valid/sa/out/040.xml"},"0bbbbc77aac8efeb9bc220b566ae1b1bf1c1c40ae7e75adc90a56eb17762fb1b","CDATA is a legal StringType; predefined references occur in actual attribute value.",[],{"Member":"xmlconf/xmltest/valid/sa/out/040.xml","Bytes":37,"Sha256":"9e80704ca1249e38744a29cbfe8a167472b91f56ae914bc00bbf80752f48b55a"}],
    ["66","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-041","URI":"valid/sa/041.xml","SECTIONS":"3.3.1 4.1 [54] [66]","OUTPUT":"valid/sa/out/041.xml"},"45938d4df2d216856c343b3c27e7cd7ef751c148cbbea79b2d21d5357ac81b84","Actual attribute contains decimal character reference 65, yielding A.",[["WFC","wf-Legalchar","constraint-satisfied",False]],{"Member":"xmlconf/xmltest/valid/sa/out/041.xml","Bytes":18,"Sha256":"b755e479e1e530fb7aac93f35573075d9b4dd1e09985f1f94fd167f4c36f724e"}],
    ["66","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-042","URI":"valid/sa/042.xml","SECTIONS":"3.3.1 4.1 [54] [66]","OUTPUT":"valid/sa/out/042.xml"},"1a890276e241b4741cabf6e76b1c7b885baee0c10f4ed84bbc1d36266d27aa23","Decimal character reference in content permits leading zeros; no attribute is used despite raw section 3.3.1.",[["WFC","wf-Legalchar","constraint-satisfied",False]],{"Member":"xmlconf/xmltest/valid/sa/out/042.xml","Bytes":12,"Sha256":"05070e959e0ac06b170bf03c6211c06eabce5150242781d8512fbb8944a28eec"}],
    ["10","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-043","URI":"valid/sa/043.xml","SECTIONS":"3.3","OUTPUT":"valid/sa/out/043.xml"},"6aa26c2bd44ebe142d7bf015bf025f86f174143dbc1dfef697d78de64727804d","Physical CRLF in CDATA attribute normalizes first to LF then space; resulting value is foo bar.",[],{"Member":"xmlconf/xmltest/valid/sa/out/043.xml","Bytes":24,"Sha256":"d78498b8757d90eed333299ac73b1cb2191886a4bd4aab7c22b942a293179ad8"}],
    ["44","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-044","URI":"valid/sa/044.xml","SECTIONS":"3.1 [44]","OUTPUT":"valid/sa/out/044.xml"},"e51d844b10df754643512cb449960e21fdbf7f6e10f8f6d2cc6b87bc7dfcfa0e","All three e empty-element tags have legal Attribute syntax; missing CDATA attributes receive declared defaults, not lexical tag text.",[],{"Member":"xmlconf/xmltest/valid/sa/out/044.xml","Bytes":116,"Sha256":"02f9d797689c90320bf9cc008c29c42d45239f12a6b4112e3d10c6d8497ebc94"}],
    ["52","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-046","URI":"valid/sa/046.xml","SECTIONS":"3.3 [52]","OUTPUT":"valid/sa/out/046.xml"},"f9630cb210dc1a22eb53236fa292cceda3295c852d4aa1e1734faa1a5480b55e","Separate ATTLIST declarations for distinct attributes are permitted.",[],{"Member":"xmlconf/xmltest/valid/sa/out/046.xml","Bytes":27,"Sha256":"00a30838cbec6898163f140c7d97705096dc47acbf585f7d68e6832889378f39"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-047","URI":"valid/sa/047.xml","SECTIONS":"3.1 [43]","OUTPUT":"valid/sa/out/047.xml"},"5fe67170c1cc6b8e8a6af68b686efa242a2073add600bc31605dd46fe6ea9d67","Physical line ending normalizes in ordinary character content.",[],{"Member":"xmlconf/xmltest/valid/sa/out/047.xml","Bytes":18,"Sha256":"35fb09cfdca447a7b99018e49c32a12cee683abd79e08acdb11c903fa561aa55"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-053","URI":"valid/sa/053.xml","SECTIONS":"4.4.2","OUTPUT":"valid/sa/out/053.xml"},"cb72801034f2a474a26b5626f9d838fd8af941e1638f4eff7e80cf80fef2ad0a","Internal entity replacement parses as complete empty e element in content.",[],{"Member":"xmlconf/xmltest/valid/sa/out/053.xml","Bytes":18,"Sha256":"68879cdbb056514cf91990e6896e43d03f492e0ac367f0dd3882a1ea2ef15fcb"}],
    ["40","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-054","URI":"valid/sa/054.xml","SECTIONS":"3.1 [40] [42]","OUTPUT":"valid/sa/out/054.xml"},"f94598b084dfc228e201bc10e459f9f7800017a155dcdb26947cc8190be3dc7d","Line breaks supply legal S before start-tag > and end-tag >.",[["production","42","production-satisfied",False]],{"Member":"xmlconf/xmltest/valid/sa/out/054.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["66","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-056","URI":"valid/sa/056.xml","SECTIONS":"3.3.1 4.1 [54] [66]","OUTPUT":"valid/sa/out/056.xml"},"15e9574c4d73246077a86334df3e0ab797e0c80c33ec06cbccd18d2641eb1705","Hexadecimal character reference in content permits leading zeros and yields A; no attribute is present.",[["WFC","wf-Legalchar","constraint-satisfied",False]],{"Member":"xmlconf/xmltest/valid/sa/out/056.xml","Bytes":12,"Sha256":"05070e959e0ac06b170bf03c6211c06eabce5150242781d8512fbb8944a28eec"}],
    ["47","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-057","URI":"valid/sa/057.xml","SECTIONS":"3.2.1 [47]","OUTPUT":"valid/sa/out/057.xml"},"5614b7bbb4a87571c319dcf26a43b8467e2620ce3dcf8b9e044f2b8ac97c7408","Children (a*) is grammatical even when a is never instantiated.",[],{"Member":"xmlconf/xmltest/valid/sa/out/057.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["53","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-059","URI":"valid/sa/059.xml","SECTIONS":"3.2 3.3 [46] [53]","OUTPUT":"valid/sa/out/059.xml"},"3ed293d5b7626e52670bdfc7b5fb98c632e06889bbd2275bc505005212bd8d22","Three declared CDATA attributes each have #IMPLIED DefaultDecl.",[],{"Member":"xmlconf/xmltest/valid/sa/out/059.xml","Bytes":116,"Sha256":"02f9d797689c90320bf9cc008c29c42d45239f12a6b4112e3d10c6d8497ebc94"}],
    ["9","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-065","URI":"valid/sa/065.xml","SECTIONS":"4.5","OUTPUT":"valid/sa/out/065.xml"},"2440ceb88149c3ba758b2f77164079800f07b4fe64934aea643e53b5a0e20bfc","Unused entity value contains a legal character reference for <; non-use gives no replacement-content parsing witness.",[],{"Member":"xmlconf/xmltest/valid/sa/out/065.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["82","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-069","URI":"valid/sa/069.xml","SECTIONS":"4.7","OUTPUT":"valid/sa/out/069.xml"},"66e4c40d6eda52f783783480d85929f3bc145fdb4f059d159c70a707d6b720d2","Notation PUBLIC identifier may omit system literal under PublicID, unlike entity ExternalID.",[],{"Member":"xmlconf/xmltest/valid/sa/out/069.xml","Bytes":62,"Sha256":"c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007"}],
    ["56","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-071","URI":"valid/sa/071.xml","SECTIONS":"3.3 3.3.1 [52] [56]","OUTPUT":"valid/sa/out/071.xml"},"62cc90a217eb4394185b645e008424b8a15e4fe9d55f7e63f8206cf4686ca3f2","ID is a legal TokenizedType; optional attribute is absent.",[],{"Member":"xmlconf/xmltest/valid/sa/out/071.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["56","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-072","URI":"valid/sa/072.xml","SECTIONS":"3.3 3.3.1 [52] [56]","OUTPUT":"valid/sa/out/072.xml"},"8e3c413dffee2aabaffa370f020e2b5eb0f2e663131e4413980d5358f27adeea","IDREF is a legal TokenizedType; optional attribute is absent.",[],{"Member":"xmlconf/xmltest/valid/sa/out/072.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["56","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-074","URI":"valid/sa/074.xml","SECTIONS":"3.3 3.3.1 [52] [56]","OUTPUT":"valid/sa/out/074.xml"},"cf3d86e2ce1eaf74780379aacd10a5622a30d257dffe817d68f247f69f4af2aa","ENTITY is a legal TokenizedType; optional attribute is absent.",[],{"Member":"xmlconf/xmltest/valid/sa/out/074.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["56","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-075","URI":"valid/sa/075.xml","SECTIONS":"3.3 3.3.1 [52] [56]","OUTPUT":"valid/sa/out/075.xml"},"fa3a52309acd2c525769a5cec1385eafd72cb3a6b6f2fb337929b0d0aee53732","ENTITIES is a legal TokenizedType; optional attribute is absent.",[],{"Member":"xmlconf/xmltest/valid/sa/out/075.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["58","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-076","URI":"valid/sa/076.xml","SECTIONS":"3.3.1","OUTPUT":"valid/sa/out/076.xml"},"92e3fdfc55940f38c1fab2e5c8fa982c97d62161df38e2a708c6744df2aab738","NOTATION has S then a parenthesized | separated list; both notation identifiers are declarations, not retrieval requests.",[],{"Member":"xmlconf/xmltest/valid/sa/out/076.xml","Bytes":116,"Sha256":"4e6d5789a7013d88efe65ba0dc08c28ca2a2959d18df4c44fc3d7790cd5f5b16"}],
    ["59","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-077","URI":"valid/sa/077.xml","SECTIONS":"3.3 3.3.1 [52] [54]","OUTPUT":"valid/sa/out/077.xml"},"5b2bad9083c1f1f5d37d3941328ce2603bffc6721258f693ed3381409644beb6","Enumeration tokens 1 and 2 satisfy Nmtoken without requiring NameStartChar.",[],{"Member":"xmlconf/xmltest/valid/sa/out/077.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["60","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-078","URI":"valid/sa/078.xml","SECTIONS":"3.3 3.3.1 [52] [54]","OUTPUT":"valid/sa/out/078.xml"},"7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3","CDATA attribute has #REQUIRED and the instance explicitly supplies v.",[],{"Member":"xmlconf/xmltest/valid/sa/out/078.xml","Bytes":17,"Sha256":"7c3555c6e03c044543f3edef4db41e5e322b18ff1b13dcf6037e751cd38ca7f5"}],
    ["60","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-079","URI":"valid/sa/079.xml","SECTIONS":"3.3 3.3.2 [52] [60]","OUTPUT":"valid/sa/out/079.xml"},"618f157658c0977dff9337ebe2e1102e46ca61126b8a74d3ed59064393aebb23","CDATA #FIXED default is v, and explicitly supplied instance value is v.",[],{"Member":"xmlconf/xmltest/valid/sa/out/079.xml","Bytes":17,"Sha256":"7c3555c6e03c044543f3edef4db41e5e322b18ff1b13dcf6037e751cd38ca7f5"}],
    ["60","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-080","URI":"valid/sa/080.xml","SECTIONS":"3.3 3.3.2 [52] [60]","OUTPUT":"valid/sa/out/080.xml"},"a7605ec929ca6f99108aeac48ced70960820b4b38a4527bc71011395bd4f693c","CDATA #FIXED v supplies omitted instance attribute.",[],{"Member":"xmlconf/xmltest/valid/sa/out/080.xml","Bytes":17,"Sha256":"7c3555c6e03c044543f3edef4db41e5e322b18ff1b13dcf6037e751cd38ca7f5"}],
    ["50","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-081","URI":"valid/sa/081.xml","SECTIONS":"3.2.1 [50]","OUTPUT":"valid/sa/out/081.xml"},"b9234b10e867139ecec22ac24c7788cf296a2446b21523a74edf37eee728391a","Nested sequence and occurrence indicators are grammatical; doc has a,b,c and c contains a.",[],{"Member":"xmlconf/xmltest/valid/sa/out/081.xml","Bytes":39,"Sha256":"1f2da25fb79f8a38dc97ea2ffc58afbffafaaa2b09b690403e867d64f77a26ba"}],
    ["72","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-082","URI":"valid/sa/082.xml","SECTIONS":"4.2 [72]","OUTPUT":"valid/sa/out/082.xml"},"3082a74d9879dbd429b04aa3afeba16d689b579534a381cba83d788b86e6affe","External parameter entity uses SYSTEM ExternalID but is never referenced.",[],{"Member":"xmlconf/xmltest/valid/sa/out/082.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["72","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-083","URI":"valid/sa/083.xml","SECTIONS":"4.2 [72]","OUTPUT":"valid/sa/out/083.xml"},"adcca2a37ee2ff297a97b0b34d1b1a1c73bd6bebcadeec866e011d41b1f6d835","External parameter entity uses PUBLIC and system literals but is never referenced.",[],{"Member":"xmlconf/xmltest/valid/sa/out/083.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["71","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-085","URI":"valid/sa/085.xml","SECTIONS":"4","OUTPUT":"valid/sa/out/085.xml"},"48c5530338f9670ad5c2a73ceac3432e87b45e85443d966f15be624885802bf0","General and parameter entities may share name e; only empty general e is referenced in content.",[],{"Member":"xmlconf/xmltest/valid/sa/out/085.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-087","URI":"valid/sa/087.xml","SECTIONS":"4.5","OUTPUT":"valid/sa/out/087.xml"},"19b41d5d06f2a3110b948f3043e06b6de382e04f9f0dbbf2cb793345be75ae0c","Character reference processing creates > in replacement text, completing foo empty-element markup at content inclusion.",[],{"Member":"xmlconf/xmltest/valid/sa/out/087.xml","Bytes":22,"Sha256":"7c6dd9e0b53ca5aa88c9cb0fb1fd7350f02fbaca88a20553b4b2a511e43b8d1a"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-088","URI":"valid/sa/088.xml","SECTIONS":"4.5","OUTPUT":"valid/sa/out/088.xml"},"c7cdf78d74a75ea11e95a3ec2c3d8a55c019f94eacc0b9b8fbebd63850994750","Replacement contains &lt;foo>; the predefined reference yields character data rather than reinterpreted element markup.",[],{"Member":"xmlconf/xmltest/valid/sa/out/088.xml","Bytes":22,"Sha256":"b8f9f3c5f7f3442003452390eb8233f2fa48e521dae5db0f33dcd10c2aabda80"}],
    ["58","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-090","URI":"valid/sa/090.xml","SECTIONS":"3.3.1","OUTPUT":"valid/sa/out/090.xml"},"793f6032c33f4fafa13f93e20568172147c80590b74aca8f020447f47ad06804","NOTATION list (n) is legal; optional attribute and its e element are absent.",[],{"Member":"xmlconf/xmltest/valid/sa/out/090.xml","Bytes":62,"Sha256":"c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007"}],
    ["56","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-091","URI":"valid/sa/091.xml","SECTIONS":"3.3.1","OUTPUT":"valid/sa/out/091.xml"},"c0747b2aa09bbb96d70b03bfba6a9585e32b61492a4fa2c858d5d4439f0b3278","ENTITY attribute defaults to e, a declared unparsed entity with declared notation n; normalized value is Name e.",[["production","5","production-satisfied",True],["VC","ValueType","constraint-satisfied",False]],{"Member":"xmlconf/xmltest/valid/sa/out/091.xml","Bytes":78,"Sha256":"ee16ad8c52f9962cba4e388546d63de7c45c6e79f12aa322b1597544822cb5a9"}],
    ["81","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-099","URI":"valid/sa/099.xml","SECTIONS":"4.3.3 [81]","OUTPUT":"valid/sa/out/099.xml"},"d0d637735835b048adc8985a7282b4e0f2f3f3c0fba39816b77ff43da279c134","Lowercase utf-8 is legal EncName and identifies UTF-8 case-insensitively.",[],{"Member":"xmlconf/xmltest/valid/sa/out/099.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["9","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-101","URI":"valid/sa/101.xml","SECTIONS":"4.5","OUTPUT":"valid/sa/out/101.xml"},"4cba4af1570a1688061e7ed048f6ac7aa20bd5107b7b2492565decedbfab6d54","Unused entity value legally contains quote character reference; no attribute inclusion occurs.",[],{"Member":"xmlconf/xmltest/valid/sa/out/101.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["10","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-102","URI":"valid/sa/102.xml","SECTIONS":"3.3.3","OUTPUT":"valid/sa/out/102.xml"},"d491db40b9119d4a5da6922418f473a155828fd21a7904ad4c6ac98301e8fb2c","Actual attribute quote character reference supplies a value quote without closing the physical literal.",[],{"Member":"xmlconf/xmltest/valid/sa/out/102.xml","Bytes":22,"Sha256":"387f1d7233cc35767941fdaeec3caee2b28f5b76b7fc8fe442744e7afe04250e"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-103","URI":"valid/sa/103.xml","SECTIONS":"3.3.3","OUTPUT":"valid/sa/out/103.xml"},"b4b22f175f372a0f2fc75f86e555d830646935134c478e7aeea1d47e284267c4","Character reference yields < character data in content, not a doc start-tag; no attribute exists.",[],{"Member":"xmlconf/xmltest/valid/sa/out/103.xml","Bytes":22,"Sha256":"0b23a1df184fba8cc518053a1ac885e06d8d22c14813022b66226f12d9c9e3b6"}],
    ["40","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-104","URI":"valid/sa/104.xml","SECTIONS":"3.1 [40]","OUTPUT":"valid/sa/out/104.xml"},"316107ccc120a317814728d3a433b7e58b6d2ec33d2c693e4d18053bf8ab8338","Attribute syntax is legal; literal tab normalizes to space in CDATA value x y.",[],{"Member":"xmlconf/xmltest/valid/sa/out/104.xml","Bytes":19,"Sha256":"1b95ade1bd056634666ffe8e9c520a0f73984ee9cf8218bec810bf49a3150494"}],
    ["10","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-105","URI":"valid/sa/105.xml","SECTIONS":"3.3.3","OUTPUT":"valid/sa/out/105.xml"},"be6b19e6184e189015947784c4a8c744b7aeb77402a918ebf1a25a3c6b742425","Actual CDATA attribute character reference preserves tab between x and y.",[],{"Member":"xmlconf/xmltest/valid/sa/out/105.xml","Bytes":22,"Sha256":"2f3840eeccc7ee49cbfe09259a014076835cf715a595f437f97df90f812bf641"}],
    ["10","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-106","URI":"valid/sa/106.xml","SECTIONS":"3.3.3","OUTPUT":"valid/sa/out/106.xml"},"f46c7eafcbc92b937ca5bbbb5ed2b6f57c76f2147e0e7bcdcad1aa7f18105aae","Actual CDATA attribute character reference preserves LF between x and y.",[],{"Member":"xmlconf/xmltest/valid/sa/out/106.xml","Bytes":23,"Sha256":"0ede3cc0edf0fe6c1e061e66a67535e5c59bbbd09d933db52e2552101bf4491a"}],
    ["10","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-107","URI":"valid/sa/107.xml","SECTIONS":"3.3.3","OUTPUT":"valid/sa/out/107.xml"},"6a2a33c3aa191c7d6ed42782a7bd49aed6c260b43265829ccfbd8988f189e857","Actual CDATA attribute character reference preserves CR between x and y.",[],{"Member":"xmlconf/xmltest/valid/sa/out/107.xml","Bytes":23,"Sha256":"f331319044d20d8f1264f09dce5f7f0b72c0dac9f59122fa2eb3c053ec48bd33"}],
    ["10","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-110","URI":"valid/sa/110.xml","SECTIONS":"3.3.3","OUTPUT":"valid/sa/out/110.xml"},"6e02e756f625281074560ef5dc2ad85fce8e5bdcdc2f3b3107967b2b0d5cee2a","Entity declaration character references produce CR LF in replacement; attribute inclusion normalizes each to space, giving x  y.",[],{"Member":"xmlconf/xmltest/valid/sa/out/110.xml","Bytes":20,"Sha256":"68f196a514a0753ed03f465deee25a6796a62cf791d0f4457301524debb2f618"}],
    ["49","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-112","URI":"valid/sa/112.xml","SECTIONS":"3.2.1 [48][49]","OUTPUT":"valid/sa/out/112.xml"},"f923229633888a952383ae87ec2ad1086d7e357539bd96b35c2c8dd589929444","Choice (a | b) is legal; only declared a is instantiated; unused b need not have an element declaration.",[],{"Member":"xmlconf/xmltest/valid/sa/out/112.xml","Bytes":18,"Sha256":"4c1f54f49799d48583fc1a9199c71718939e88908c3d27a824e8b887a6f539cf"}],
    ["52","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-113","URI":"valid/sa/113.xml","SECTIONS":"3.3 [52][53]","OUTPUT":"valid/sa/out/113.xml"},"ad68b9884e9e5003eda31c7394b127ba0013cbffe9e125aa62a51fba5d47e497","ATTLIST for unused e is legal; an attribute declaration does not require that element to occur.",[],{"Member":"xmlconf/xmltest/valid/sa/out/113.xml","Bytes":11,"Sha256":"cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-115","URI":"valid/sa/115.xml","SECTIONS":"3.3.3","OUTPUT":"valid/sa/out/115.xml"},"738337bb46c142f6950825850fe9c93c54fbb7fe06772181ce118f3a321de01c","Forward general entity reference e2 within e1 resolves to v at content inclusion; this is not an attribute default or attribute reference.",[],{"Member":"xmlconf/xmltest/valid/sa/out/115.xml","Bytes":12,"Sha256":"7d7b5847dbe258c539860bcbc5abfd920594e1c8cd04e5ca38220568dabb4c8d"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-117","URI":"valid/sa/117.xml","SECTIONS":"4.5","OUTPUT":"valid/sa/out/117.xml"},"298b129881b69782c2767d085029e7585dd34f57ec3250f47cf073d8d1ed5627","Entity replacement is single ] in content, which is legal CharData.",[],{"Member":"xmlconf/xmltest/valid/sa/out/117.xml","Bytes":12,"Sha256":"da3e052d8a393b7cbb421d2b04bd7a3211b1227d283e74117acfc037189f10af"}],
    ["43","production-satisfied",{"ENTITIES":"none","RECOMMENDATION":"XML1.0","NAMESPACE":"yes","TYPE":"valid","ID":"valid-sa-118","URI":"valid/sa/118.xml","SECTIONS":"4.5","OUTPUT":"valid/sa/out/118.xml"},"21b2892b4b7621b92fd66a50aa0ff187796ad59990693f5416f5e4574547d7f3","Entity replacement is ]] in content, not the forbidden complete ]]> delimiter.",[],{"Member":"xmlconf/xmltest/valid/sa/out/118.xml","Bytes":13,"Sha256":"487af224360758a5a0b4ec20e00f3284cf14c8cbd07039af8f497eadf4c26e05"}],
):
    rationale = detail + (
        ' Original bytes decode strictly as UTF-8 before grammar assessment.'
        ' Grammar satisfaction is local, not whole-document acceptance or validation.'
        ' Raw TYPE and SECTIONS are retained even where the original citation is misleading.'
        ' Required companions are empty: external declarations and notation identifiers are not fetched;'
        ' no external reference is exercised. Historical OUTPUT identity is separate from an output oracle.'
        ' Static original-byte review only; no parser, validation, diagnostic-order, retrieval or runtime credit.')
    CURATED_PRODUCTIONS[attrs['ID']] = {
        'Member': 'xmlconf/xmltest/' + attrs['URI'],
        'Catalog': 'xmlconf/xmltest/xmltest.xml', 'CatalogAttributes': attrs,
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': 'production', 'Key': key,
        'Expectation': expectation, 'Rationale': rationale,
        'RequiredCompanions': [], 'HistoricalOutput': output,
        'AdditionalRules': [
            {'Kind': kind, 'Key': rule, 'Expectation': result, 'Rationale': rationale,
             **({'RequiresValidation': True} if validation else {})}
            for kind, rule, result, validation in additional]
    }


# Final mandatory applicable originals: static Fifth Edition relevance only.
# Literal TEST attributes remain separate from authenticated DTD-effective attributes.
for number, category, sha, kind, key, expectation, anchor, detail in (
    ('20', 'invalid', 'c0381fe3208f61aa135fed0165019248451b01652d50143c1b924ced74aa3882', 'production', '8', 'production-violated', 'AVNormalize',
     'The character reference preserves TAB in abc TAB xyz after normalization; Nmtokens requires #x20 separators. This is validity-only, not malformed AttValue grammar; section 3.3.1 NMTOKENS validity applies.'),
    ('22', 'valid', '4d9dcafa6554ea4528a1a3622132f365c669781b011cb41cace63767c3e1e4ea', 'production', '23', 'production-satisfied', 'charencoding',
     'The UTF-8 BOM is an encoding signature, not markup or CharData. Section 4.3.3 permits it; after strict UTF-8 decoding the XML declaration matches [23].'),
    ('24', 'valid', '39682dc4e8210578ec916631d05867c0154e256f49718ab1c2ccf543cc718174', 'production', '43', 'production-satisfied', 'syntax',
     'Content uses EntityRef gt and CharRef 62 after two closing brackets; the forbidden literal CharData delimiter does not occur. The internal gt declaration is greater-than, permitted by section 4.6; replacement text is not a literal source delimiter.'),
    ('27', 'not-wf', '65a9c205013317498d5c20db00c7cd9df7a00fadc442fafa72d7206648a04edb', 'production', '2', 'related-prose-error', 'charencoding',
     'Raw ED A0 80 ED B0 80 at offset 43 length 6 is illegal UTF-8, not a supplementary scalar or two decoded Char violations. Fatal decoding precedes grammar. Reconciles DiagnosticOracle.cs existing E27 pin; no duplicate diagnostic execution claim.'),
    ('29', 'valid', 'd4b2c632809a897c813d29b36787957e84a21750066758c6f5bed18a045c0770', 'production', '41', 'production-satisfied', 'sec-lang-tag',
     'xml:lang attributes nds and art-lojban have grammatical Attribute/AttValue syntax. Fifth Edition section 2.12 uses language-tag prose and removes productions 33 through 38; no historical ISO language-production or registration verdict is inferred.'),
    ('41', 'valid', '91ae7058d30d7e5d54a1812673f9e7f407ff7b6ce99042950a5298216203ce1a', 'production', '10', 'production-satisfied', 'sec-lang-tag',
     'Empty quoted xml:lang matches AttValue. Section 2.12 explicitly permits the empty string to indicate no language information; this is prose, not a restored historical language production.'),
    ('48', 'valid', 'ef55d2296bf77e7a07b069c855e23a73e5004ae84d03f09f6afd1ac8e12bcf54', 'VC', 'elementvalid', 'constraint-satisfied', 'elementvalid',
     'foo is declared ANY and contains hello character data, permitted by Element Valid clause 2. Content grammar [43] is separate from this validity judgment.'),
    ('61', 'not-wf', 'ff6abbe1012405bf727942aacac975423362e809e4641ad38fab1d282d4cd8ea', 'production', '80', 'related-prose-error', 'charencoding',
     'ASCII bytes declare UTF-16 without its mandatory BOM; actual bytes are not in the declared encoding. Local EncodingDecl syntax is not the failure. Reconciles DiagnosticOracle.cs existing E61 pin, not a physical BOM contradiction or new diagnostic execution claim.'),
):
    case_id = 'rmt-e2e-' + number
    attrs = {'RECOMMENDATION': 'XML1.0-errata2e', 'SECTIONS': 'E' + number,
             'URI': 'E' + number + '.xml', 'ID': case_id, 'TYPE': category}
    CURATED_NAMED[case_id] = {
        'Member': 'xmlconf/eduni/errata-2e/' + attrs['URI'],
        'Catalog': 'xmlconf/eduni/errata-2e/errata2e.xml',
        'LiteralCatalogAttributes': attrs,
        'CatalogAttributes': {'ENTITIES': 'none', 'NAMESPACE': 'yes', **attrs},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': kind, 'Key': key,
        'Expectation': expectation, 'RequiredCompanions': [], 'HistoricalOutput': None,
        **({'RequiresValidation': True} if number == '20' else {}),
        'RecommendationLinks': [TARGETS['XML10-ed5'] + '#' + anchor],
        'Rationale': detail + ' Historical erratum labels are not Fifth Edition rule keys. Static original-byte review only; no parser, validation, retrieval, output comparison or execution verdict.'}

# All nine mappings require bind_archive's unchanged explicit authenticated overlay.
# 007 retains its existing transport pin unchanged; no duplicate evidence is added.
for number, case_id, sections, category, sha, kind, key, expectation, detail in (
    ('001', 'hst-bh-001', '2.2 [2], 4.1 [66]', 'not-wf', 'b2ca9dde9200bcdaefa3283086042873e4324c7bfac24f020fef8dc3acafc6fc', 'WFC', 'wf-Legalchar', 'constraint-violated', 'Actual reference is hexadecimal, despite the catalog description saying decimal.'),
    ('002', 'hst-bh-002', '2.2 [2], 4.1 [66]', 'not-wf', '7481b3fc7c50b7adb7ff28a82664ec7293c1453f042a9b7f4da0eb3dcc3a97b5', 'WFC', 'wf-Legalchar', 'constraint-violated', 'Actual reference is decimal, despite the catalog description saying hexadecimal.'),
    ('003', 'hst-bh-003', '2.2 [2], 4.1 [66]', 'not-wf', '1227d4d627648bd055521a734caeb3ee1aee65af27a4f570b23b6433bd56e27a', 'WFC', 'wf-Legalchar', 'constraint-violated', 'Actual reference is hexadecimal, despite the catalog description saying decimal.'),
    ('004', 'hst-bh-004', '2.2 [2], 4.1 [66]', 'not-wf', 'e350568ae35e236404b102baf397d754e2750d708e06cf7f289dc1c5315292dd', 'WFC', 'wf-Legalchar', 'constraint-violated', 'Actual reference is decimal, despite the catalog description saying hexadecimal.'),
    ('005', 'hst-bh-005', '3.1 [41]', 'invalid', 'c930086b623e842c8ba1ad0463f026b0059a9c301eaef4762a71ea9e9cf698fd', 'VC', 'ValueType', 'constraint-violated', 'xmlns:xml is grammatical Attribute syntax but has no attribute declaration; the reserved binding is correct. XML section 3.3 requires declared attributes for validity, including namespace declarations; no namespace-binding error is asserted.'),
    ('006', 'hst-bh-006', '3.1 [41]', 'invalid', '72e049020e89f3d3aa9557294feff27bc67f4e35f277d772c3e25f41fe055791', 'VC', 'ValueType', 'constraint-violated', 'xmlns:foo is grammatical Attribute syntax but undeclared. XML section 3.3 requires declared attributes for validity; this is not a namespace-binding error.'),
    ('008', 'hst-lhs-008', '4.3.3', 'not-wf', 'b79f9e33fed1756114406089b89d7dd77edd7d5e10512703c6d35cd1281f8783', 'production', '80', 'related-prose-error', 'UTF-16BE BOM and UTF-16BE-coded declaration naming utf-8 conflict. Reconciles DiagnosticOracle.cs existing 86-byte pin; local EncodingDecl syntax is not the failure, and no new diagnostic execution is claimed.'),
    ('009', 'hst-lhs-009', '4.3.3', 'not-wf', '56e5b24929e94ad20dd3c8038391554253fd7a26cd5cb2c14078b939fad09375', 'production', '80', 'related-prose-error', 'UTF-16BE BOM is followed by ASCII octets, not UTF-16-coded XML markup. The ASCII-looking declaration is not a valid decoded XML declaration under the BOM-selected encoding. Encoding failure precedes grammar; do not invent an EncodingDecl syntax verdict.'),
):
    attrs = {'SECTIONS': sections, 'URI': number + '.xml', 'ID': case_id, 'TYPE': category}
    detail += (' The reference lexically matches [66] but denotes a value above #x10FFFF, excluded by [2]; Legal Character is the WFC, not a failed digit grammar. No overflow reproduction or recovery claim.' if number <= '004' else '')
    CURATED_NAMED[case_id] = {
        'Member': 'xmlconf/eduni/misc/' + number + '.xml',
        'Catalog': 'xmlconf/eduni/misc/ht-bh.xml', 'LiteralCatalogAttributes': attrs,
        'CatalogAttributes': {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0', 'NAMESPACE': 'yes', **attrs},
        'Sha256': sha, 'Profile': 'XML10-ed5', 'Kind': kind, 'Key': key,
        'Expectation': expectation, 'RequiredCompanions': [], 'HistoricalOutput': None,
        'RecommendationLinks': [TARGETS['XML10-ed5'] + '#' + ('charencoding' if number >= '007' else key)],
        'Rationale': detail + ' Original root base eduni/namespaces/misc/ is corrected only by the explicit nine-case overlay to eduni/misc/; literal/effective catalog attributes are unchanged. Static original-byte review only; no parsing, validation, retrieval, output comparison or execution verdict.'}


def curated(case, target, rules):
    pin = CURATED_NAMED.get(case['Id']) or CURATED_PRODUCTIONS.get(case['Id'])
    if pin and pin['Profile'] == target:
        require(case['InputSha256'] is None or case['InputSha256'] == pin['Sha256'],
                'curated fixture input hash mismatch: ' + case['Id'])
        require(all(case['Attributes'].get(k) == v for k, v in pin['CatalogAttributes'].items()),
                'curated fixture catalog metadata mismatch: ' + case['Id'])
        links = [pin, *pin.get('AdditionalRules', [])]
        pairs = [(link['Kind'], link['Key']) for link in links]
        require(len(set(pairs)) == len(pairs), 'duplicate curated fixture rule')
        require(all(any((r['Kind'], r['Key']) == pair for r in rules) for pair in pairs),
                'curated fixture rule missing')
        return [{'EvidenceKind': 'curated-fixture-level-not-original-exact-SECTIONS',
                 **{k: pin[k] for k in ('Profile', 'Member', 'Catalog', 'CatalogAttributes')},
                 **{k: link[k] for k in ('Kind', 'Key', 'Expectation', 'Rationale')},
                 **({'RequiredCompanions': pin['RequiredCompanions']}
                    if 'RequiredCompanions' in pin else {}),
                 **({'RecommendationLinks': pin['RecommendationLinks']}
                    if 'RecommendationLinks' in pin else {}),
                 'PinnedInputSha256': pin['Sha256'],
                 'InputHashMatched': case['InputSha256'] == pin['Sha256'],
                 **({'RequiresValidation': link['Kind'] == 'VC'}
                    if link['Kind'] != 'production' else
                    {'RequiresValidation': True} if link.get('RequiresValidation') is True else {}),
                 'Claim': ('Reviewed fixture relevance only; nonvalidating observations cannot prove namespace validity.'
                           if target == 'NS10-ed3' and link['Kind'] == 'production' and link.get('RequiresValidation') is True else
                           'Reviewed fixture relevance only; nonvalidating observations cannot prove validity.'
                           if link['Kind'] == 'production' and link.get('RequiresValidation') is True else
                           'Reviewed fixture relevance only; not general rule conformance or an execution verdict.'
                           if link['Kind'] == 'production' else
                           'Reviewed fixture relevance only; nonvalidating observations do not prove validity expectations.')}
                for link in links]
    if target != 'XML10-ed5' or case['Id'] not in CURATED_TRANSPORT:
        return []
    sha, key, rationale = CURATED_TRANSPORT[case['Id']]
    require(case['InputSha256'] is None or case['InputSha256'] == sha,
            'curated fixture input hash mismatch: ' + case['Id'])
    require(any(r['Kind'] == 'production' and r['Key'] == key for r in rules),
            'curated fixture rule missing')
    return [{'EvidenceKind': 'curated-fixture-level-not-original-exact-SECTIONS',
             'Profile': target, 'Kind': 'production', 'Key': key, 'PinnedInputSha256': sha,
             'InputHashMatched': case['InputSha256'] == sha, 'Rationale': rationale,
             'SourceTest': 'tests/System.Text.Xml.Tests/CorpusTransportAgreementTests.cs',
             'Claim': 'Reviewed fixture relevance only; not general rule conformance or an execution verdict.'}]


def bind_archive(matrix, path, *, fixture_outputs=False, verify_snapshot=False):
    """Bind observations to catalog-selected members, never report-supplied paths."""
    raw = read_regular(path, 64 * 1024 * 1024)
    require(digest(raw) == ARCHIVE, 'archive pin mismatch')
    # Fixed repository sibling, not sys.path or any report/CLI-selected module.
    spec = importlib.util.spec_from_file_location(
        '_rule_index_catalog', Path(__file__).resolve().with_name('verify-canonical-corpus.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    overlay_ids = ['hst-bh-%03d' % i for i in range(1, 7)] + [
        'hst-lhs-%03d' % i for i in range(7, 10)]
    correction = {
        'ManifestSha256': MANIFEST,
        'FromBaseUri': 'eduni/namespaces/misc/', 'ToBaseUri': 'eduni/misc/',
        'Reason': 'The 20130923 root catalog points its misc TESTCASES at eduni/namespaces/misc/, '
                  'but the eduni-misc entity and all nine inputs reside in eduni/misc/. '
                  'Change only xml:base in memory.'}
    require(matrix['AppliedOverlay'] == {'Correction': correction, 'CaseIds': overlay_ids},
            'unapproved matrix overlay')
    members = {m['Member']: m for m in matrix['Provenance']['SelectedSnapshot']['Members']}
    bindings = []
    fixture_sources = []
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        require(len(archive.infolist()) == 3697 and
                len(set(archive.namelist())) == 3697, 'archive layout drift')
        require(all(entry.file_size <= 4 * 1024 * 1024 for entry in archive.infolist()),
                'archive member size limit')
        inventory = module.catalog(archive)
        if verify_snapshot:
            count = matrix['Provenance']['SelectedSnapshot']['ArchiveMembers']
            require(type(count) is int and count == len(archive.infolist()),
                    'snapshot archive member count drift')
            for name, member in members.items():
                content = archive.read(name)
                require(member == {'Member': name, 'Bytes': len(content), 'Sha256': digest(content)},
                        'selected snapshot archive identity drift: ' + name)
            require(members.get('xmlconf/xmlconf.xml', {}).get('Sha256') == MANIFEST,
                    'manifest absent from selected snapshot')
        identities = {}

        def identity(name):
            if name not in identities:
                content = archive.read(name)
                identities[name] = {'Member': name, 'Bytes': len(content), 'Sha256': digest(content)}
            return identities[name]

        for target in TARGETS:
            cases = next(r['Results'] for r in matrix['Rows'] if r['Profile']['Id'] == target)
            require(len(cases) == len(inventory), 'archive catalog count drift')
            verified = []
            for ordinal, (original, case) in enumerate(zip(inventory, cases), 1):
                require(case['Id'] == original['Id'] and case['Attributes'] == original['Attributes'],
                        'archive ordered catalog identity drift')
                name = original['InputMember']
                raw_name = name
                if original['Id'] in overlay_ids:
                    index = overlay_ids.index(original['Id']) + 1
                    require(name == 'xmlconf/eduni/namespaces/misc/%03d.xml' % index and
                            original['Attributes']['URI'] == '%03d.xml' % index,
                            'original overlay member drift')
                    name = 'xmlconf/eduni/misc/%03d.xml' % index
                pin = CURATED_NAMED.get(case['Id']) or CURATED_PRODUCTIONS.get(case['Id'])
                if pin and pin['Profile'] == target and 'RequiredCompanions' in pin:
                    require(pin['Member'] == name,
                            'reviewed fixture catalog member mismatch: ' + case['Id'])
                    source = identity(pin['Member'])
                    require(source['Sha256'] == pin['Sha256'],
                            'reviewed fixture original hash mismatch: ' + case['Id'])
                    companions = []
                    for companion in pin['RequiredCompanions']:
                        actual_companion = identity(companion['Member'])
                        require(actual_companion == companion,
                                'reviewed companion identity mismatch: ' + case['Id'])
                        companions.append(actual_companion)
                    fixture = {'Profile': target, 'Id': case['Id'],
                               'Original': source, 'RequiredCompanions': companions}
                    if fixture_outputs:
                        attrs = original['Attributes']
                        # Older pins store literal TEST attributes. Compare effective attributes,
                        # applying only the authenticated root DTD's defaults (explicit values win).
                        effective = {'ENTITIES': 'none', 'RECOMMENDATION': 'XML1.0',
                                     'NAMESPACE': 'yes', **pin['CatalogAttributes']}
                        require(effective == attrs and
                                attrs['ID'] == case['Id'],
                                'reviewed fixture catalog metadata mismatch: ' + case['Id'])
                        expected = original['ExpectedMember']
                        require((('OUTPUT' not in attrs) and expected is None) or
                                (isinstance(attrs.get('OUTPUT'), str) and bool(attrs['OUTPUT']) and
                                 expected is not None),
                                'reviewed fixture OUTPUT join mismatch: ' + case['Id'])
                        fixture['HistoricalOutput'] = identity(expected) if expected is not None else None
                        if 'HistoricalOutput' in pin:
                            pinned = pin['HistoricalOutput']
                            require((pinned is None or (isinstance(pinned, dict) and
                                    type(pinned.get('Bytes')) is int)) and
                                    fixture['HistoricalOutput'] == pinned,
                                    'reviewed fixture OUTPUT identity mismatch: ' + case['Id'])
                    fixture_sources.append(fixture)
                sha = case['InputSha256']
                if sha is None:
                    require(case['Status'] not in {'pass', 'fail'}, 'null input cannot pass/fail')
                    continue
                actual = identity(name)
                require(sha == actual['Sha256'] and members.get(name) == actual,
                        'input does not match exact archive/snapshot member: ' + case['Id'])
                verified.append({'Ordinal': ordinal, 'Id': case['Id'],
                                 'CatalogInputMember': raw_name, **actual})
            bindings.append({'Id': target, 'Bindings': verified})
    return {'ArchiveSha256': ARCHIVE, 'ArchiveBytes': len(raw),
            **({'SelectedSnapshot': matrix['Provenance']['SelectedSnapshot'],
                'SelectedSnapshotBinding': 'Every supplied selected-snapshot member length/hash matched '
                'the pinned archive bytes; no consumed-file or execution authenticity is established.'}
               if verify_snapshot else {}),
            'Scope': 'Ordered original catalog identities and non-null input member bytes/hash/length '
                     'matched to the same selected snapshot record; canonical nine-case overlay only. '
                     'Null inputs remain not-run. No execution or binary authentication.',
            'Profiles': bindings,
            'StaticFixtureSourceVerification': {
                'Claim': 'Reviewed original XML and required companion bytes/hash/length only, '
                         'including null inputs. This does not establish parser retrieval, snapshot membership '
                         'or execution. Only archive member names pinned in source are used for these checks.',
                **({'HistoricalOutputScope':
                    'Historical catalog OUTPUT member bytes/hash/length or explicit null when absent, '
                    'for these fixtures only, independent of observed input/hash including null. '
                    'No snapshot membership, execution, output comparison, validation or retrieval is established.'}
                   if fixture_outputs else {}),
                'Fixtures': fixture_sources}}


def validate_candidate(matrix):
    """Only the full ordinary original-byte profile, with structured observations."""
    def exact(actual, expected, label):
        require(encode(actual) == encode(expected), label)

    current = routing.matrix(matrix, 'owned')
    require(matrix['Mode'] == 'edition-matrix' and matrix['Engine'] == 'production' and
            matrix['Transport'] == 'Public candidate original-byte Stream; strict UTF8/UTF16',
            'unsupported candidate engine/transport')
    require('ProductionDecodedPolicy' not in matrix and matrix['ProductionStructuredOutcomes'] is True,
            'candidate requires byte transport and opted-in structured outcomes')
    exact(matrix['ProductionPolicy'], dict(
        Reader='XmlSerializerOptions.CreateReader(Stream)', **routing.policy(current), AllowDtd=True,
        Parser='Core candidate behind public production facade; not System.Xml byte parser',
        Encoding='strict-utf8-utf16-bom-and-declaration', Dtd='bounded-internal-only',
        ExternalResolution='denied', UnresolvedValues='denied', EntityDepthLimit=64,
        ContentModelDepthLimit=64, BufferSize=4096, CompleteProfile=False), 'candidate policy drift')
    exact(matrix['ProcessingAxes'], dict(
        Xml='XML10-ed5', Namespaces='NS10-ed3', PairingAuthority='harness-choice-not-w3c-required',
        NamespaceProcessing='aware', NamespaceDisabled='not-implemented', Validation='nonvalidating',
        Validating='not-implemented', Dtd='bounded-internal-public-candidate', ExternalResolution='denied',
        Source='retained-local-snapshot-bytes',
        Transport='public-candidate-original-byte-stream-strict-utf8-utf16',
        SourceByteLimit=4194304, DocumentCharacterLimit=16777216, OutputCharacterLimit=None,
        ElementDepthLimit=1024, EntityCharacterLimit=1048576, EntityDepthLimit=64,
        ContentModelDepthLimit=64, CompleteProfile=False), 'candidate axes/limits drift')
    for key in ('DecodedPolicy', 'OptionalEncodingProbe', 'InternalDtdValidityProbe', 'HistoricalEditionAdjudication'):
        require(matrix[key] is None, 'unsupported candidate option: ' + key)
    for key, value in dict(CaseCharacters=16777216, ExecutionLimit=10000, WorkLimit=167772160000,
                           FileLimit=4194304, TotalLimit=67108864, AttributeLimit=1048576,
                           ReportLimit=67108864).items():
        exact(matrix[key], value, 'candidate limit: ' + key)
    for key, value in dict(ExpectedCases=2585, ActualCases=2585, CountMatches=True,
                           IdentityVerified=False, HistoricalIdentity=None, TransitionLedger=None).items():
        exact(matrix['Baseline'][key], value, 'candidate baseline: ' + key)
    identity = matrix['EngineIdentity']
    xml_exception_type = processing_exception_type(identity, True, current)
    require(identity['Engine'] == 'production' and identity['VerifiedSourceBinaryProvenance'] is False and
            identity['BuildAssertion']['Status'] == 'unverified-build-assertion', 'candidate identity assertion')
    require(identity['Runtime']['Framework'] == matrix['Runtime'] and
            all(isinstance(v, str) and v for v in identity['Runtime'].values()), 'candidate runtime shape')
    components = [identity['Tool'], *identity['Components']]
    exact([c['Role'] for c in components], ['XmlConformance', 'production-public-candidate-reader',
          'System.Xml-support-not-production-parser'], 'candidate component roles')
    for component in components:
        require(all(isinstance(component[k], str) and component[k] for k in
                    ('Name', 'AssemblyVersion', 'InformationalVersion', 'FileVersion',
                     'SourceRevisionBuildAssertion')), 'candidate component shape')
    provenance = matrix['Provenance']
    require(provenance['ExtractedCorpusVerified'] is False, 'candidate cannot verify extracted tree')
    snapshot = provenance['SelectedSnapshot']
    for key, value in dict(Verified=True, ArchiveMemberPrefix='xmlconf/', OverlayControlExcluded=True,
                           ArchiveLimit=67108864, MemberLimit=100000, ExpandedLimit=268435456).items():
        exact(snapshot[key], value, 'candidate snapshot: ' + key)
    members = snapshot['Members']
    require(isinstance(members, list) and 1 <= len(members) <= 10000, 'candidate member bound')
    for member in members:
        name = member['Member']
        require(isinstance(name, str) and name.startswith('xmlconf/') and '\\' not in name and
                all(p not in ('', '.', '..') for p in name.split('/')) and
                type(member['Bytes']) is int and 0 <= member['Bytes'] <= 4194304,
                'candidate snapshot member shape')
    exact([m['Member'] for m in members], sorted({m['Member'] for m in members},
          key=lambda n: n.encode('utf-16-be')), 'candidate snapshot order/duplicates')
    exact(snapshot['Files'], len(members), 'candidate snapshot count')
    exact(snapshot['Bytes'], sum(m['Bytes'] for m in members), 'candidate snapshot bytes')
    require(type(matrix['SnapshotBytes']) is int and
            snapshot['Bytes'] <= matrix['SnapshotBytes'] <= 67108864, 'candidate snapshot budget')
    require(matrix['BehaviorSelection'] == 'all-applicable' and matrix['SelectedCases'] == [],
            'candidate index requires full all-applicable report')
    ids = [*(f'XML10-ed{i}' for i in range(1, 6)), 'XML11-ed1', 'XML11-ed2',
           'NS10-ed1', 'NS10-ed2', 'NS10-ed3', 'NS11-ed1', 'NS11-ed2']
    require([r['Profile']['Id'] for r in matrix['Rows']] == ids, 'candidate profile roster/order')
    dates = ('1998/REC-xml-19980210', '2000/REC-xml-20001006', '2004/REC-xml-20040204/',
             '2006/REC-xml-20060816/', '2008/REC-xml-20081126/', '2004/REC-xml11-20040204/',
             '2006/REC-xml11-20060816/', '1999/REC-xml-names-19990114/',
             '2006/REC-xml-names-20060816/', '2009/REC-xml-names-20091208/',
             '2004/REC-xml-names11-20040204/', '2006/REC-xml-names11-20060816/')
    cached = {}
    for row, date in zip(matrix['Rows'], dates):
        target = row['Profile']['Id']
        supported = target in TARGETS
        profile = row['Profile']
        for key, value in dict(
                RecommendationUri='https://www.w3.org/TR/' + date,
                Status='unsupported' if '11' in target else 'unverified',
                Availability='supported-processing-combination' if supported else
                'unsupported-deferred' if '11' in target else 'historical-no-selectable-mode',
                CompleteConformance='unverified', HistoricalBinarySupport='unverified',
                RecommendationFamily='namespaces' if target.startswith('NS') else 'xml',
                Version='1.1' if '11' in target else '1.0', Edition=target[-1],
                PairingAuthority='harness-choice-not-w3c-required',
                ProcessingCombination='XML10-ed5/NS10-ed3' if supported else None,
                ExecutionPolicy='explicit-selection-and-legacy-policy-only' if supported else 'inventory-only').items():
            exact(profile[key], value, 'candidate profile: ' + key)
        refs = {'NS10-ed1': ['XML10-ed1'], 'NS10-ed2': ['XML10-ed4'],
                'NS10-ed3': ['XML1.0-edition-unspecified'], 'NS11-ed1': ['XML10-ed3', 'XML11-ed1'],
                'NS11-ed2': ['XML10-ed4', 'XML11-ed2']}
        exact(profile['NormativeXmlReferences'], refs.get(target, []), 'candidate normative references')
        require(isinstance(profile['AvailabilityReason'], str) and profile['AvailabilityReason'],
                'candidate profile reason')
        cases = row['Results']
        require(len(cases) == 2585 and digest(encode([[c['Id'], c['Attributes']] for c in cases])) == FINGERPRINT,
                'candidate ordered IDs/full attributes drift')
        for ordinal, case in enumerate(cases, 1):
            exact(case['Ordinal'], ordinal, 'candidate ordinal drift')
            require(all(isinstance(case[k], str) and len(case[k]) <= 65536 for k in
                        ('Status', 'ExecutionStatus', 'CoverageStatus', 'CoverageReason', 'Reason')),
                    'candidate observation text shape')
            require(case['CoverageStatus'] in {'applicable', 'policy-excluded', 'not-applicable',
                    'optional', 'unresolved', 'harness-error'} and case['OriginalCoverageStatus'] is None and
                    case['OriginalCoverageReason'] is None, 'candidate coverage/adjudication')
            sha = case['InputSha256']
            require(sha is None or (isinstance(sha, str) and re.fullmatch('[0-9a-f]{64}', sha)),
                    'candidate input hash shape')
            validate_case_status(case, target)
            evidence = case['ProductionEvaluation']
            if sha is None or case['ExecutionStatus'] == 'indeterminate':
                require(evidence is None, 'candidate unexecuted/indeterminate evidence must be null')
            else:
                require(isinstance(evidence, dict) and set(evidence) ==
                        {'Outcome', 'ExceptionType', 'LineNumber', 'LinePosition', 'SourceUri'},
                        'candidate structured evidence schema')
                outcome = evidence['Outcome']
                require(outcome in ('accepted-to-eof', 'rejected', 'policy-excluded'), 'candidate outcome')
                if outcome == 'accepted-to-eof':
                    require(all(evidence[k] is None for k in
                            ('ExceptionType', 'LineNumber', 'LinePosition', 'SourceUri')), 'candidate EOF evidence')
                else:
                    validate_processing_exception(evidence, xml_exception_type)
                    for key in ('LineNumber', 'LinePosition'):
                        require(evidence[key] is None or (type(evidence[key]) is int and
                                0 <= evidence[key] <= 2147483647), 'candidate exception coordinate')
                    require((evidence['LineNumber'] is None) == (evidence['LinePosition'] is None),
                            'candidate partial coordinates')
                    require(evidence['SourceUri'] is None or (isinstance(evidence['SourceUri'], str) and
                            len(evidence['SourceUri']) <= 65536), 'candidate source URI')
                expected = 'policy-excluded' if outcome == 'policy-excluded' else (
                    'pass' if (outcome == 'accepted-to-eof') == (case['Attributes']['TYPE'] in ('valid', 'invalid'))
                    else 'fail')
                require(case['Status'] == expected, 'candidate outcome/status/TYPE disagreement')
            if sha is not None:
                require(supported, 'candidate execution outside supported profile')
                observation = [sha, case['Status'], case['Reason'], evidence]
                require(ordinal not in cached or cached[ordinal] == observation,
                        'candidate shared execution disagreement')
                cached[ordinal] = observation
    require(cached, 'candidate report has no executions')
    exact(matrix['Executions'], len(cached), 'candidate execution count')
    exact(matrix['ReservedWork'], len(cached) * 16777216, 'candidate work reservation')


def build(matrix, registry, *, archive=None, fixture_outputs=False):
    candidate = 'ProductionPolicy' in matrix
    current = routing.matrix(matrix, 'owned' if candidate else 'historical')
    binding = None
    if candidate:
        require(archive is not None, 'candidate index requires a real pinned archive')
        validate_candidate(matrix)
    else:
        require(matrix['Mode'] == 'edition-matrix' and matrix['Engine'] == 'production' and
                matrix['Transport'] == 'Stream', 'unsupported matrix engine/transport')
        axes = matrix['ProcessingAxes']
        require(all(axes.get(k) == v for k, v in {
            'Xml': 'XML10-ed5', 'Namespaces': 'NS10-ed3', 'Validation': 'nonvalidating',
            'NamespaceProcessing': 'aware', 'Dtd': 'internal-allowed', 'ExternalResolution': 'denied',
            'Source': 'retained-local-snapshot-bytes',
            'Transport': 'original-byte-stream-bom-and-declaration', 'CompleteProfile': False}.items()),
            'unsupported processing semantics')
    axes = matrix['ProcessingAxes']
    provenance = matrix['Provenance']
    require(matrix['ManifestSha256'] == MANIFEST and provenance['ArchiveSha256'] == ARCHIVE and
            provenance['MatchesPinnedArchive'] is True and provenance['SelectedSnapshotVerified'] is True and
            provenance['SelectedSnapshot']['Verified'] is True and
            (candidate or matrix['Baseline']['IdentityVerified'] is True), 'unverified matrix provenance assertions')
    identity = matrix['EngineIdentity']
    require(identity['Engine'] == 'production' and isinstance(identity['Components'], list), 'engine identity shape')
    processing_exception_type(identity, candidate, current)
    for component in [identity['Tool'], *identity['Components']]:
        require(re.fullmatch('[0-9a-f]{64}', component['Sha256']) and
                component['HashStatus'] == 'observed-on-disk-file-not-verified-loaded-image',
                'unsupported component identity')
    if not candidate:
        historical = matrix['Baseline']['HistoricalIdentity']
        require(all(historical.get(k) is True for k in
                    ('IdentityVerified', 'OrderedIdsVerified', 'EffectiveTestAttributesVerified')),
                'historical inventory not verified')
    members = provenance['SelectedSnapshot']['Members']
    require(isinstance(members, list) and len(members) <= 10000, 'snapshot member bound')
    require(len({m['Member'] for m in members}) == len(members), 'duplicate snapshot member')
    for member in members:
        require(isinstance(member['Member'], str) and type(member['Bytes']) is int and
                0 <= member['Bytes'] <= LIMIT and re.fullmatch('[0-9a-f]{64}', member['Sha256']),
                'invalid snapshot member identity')
    snapshot_hashes = {m['Sha256'] for m in members}
    if candidate:
        binding = bind_archive(matrix, archive, fixture_outputs=fixture_outputs, verify_snapshot=True)
    profiles = registry['Profiles']
    require(isinstance(profiles, list) and 1 <= len(profiles) <= 32, 'registry profile bound')
    require(len({p['Id'] for p in profiles}) == len(profiles), 'duplicate registry profile')
    output = []
    for target, uri in TARGETS.items():
        rows = [r for r in matrix['Rows'] if r['Profile']['Id'] == target]
        require(len(rows) == 1, 'missing/duplicate target row')
        row = rows[0]
        require(row['Profile']['ProcessingCombination'] == 'XML10-ed5/NS10-ed3' and
                row['Profile']['RecommendationUri'] == uri, 'target profile drift')
        cases = row['Results']
        require(len(cases) == 2585 and len({c['Id'] for c in cases}) == 2585 and
                digest(encode([[c['Id'], c['Attributes']] for c in cases])) == FINGERPRINT,
                'ordered IDs/full attributes fingerprint drift')
        matches = [p for p in profiles if p['Id'] == target]
        require(len(matches) == 1, 'missing registry target')
        profile = matches[0]
        require(profile['RecommendationUri'] == uri and
                re.fullmatch('[0-9a-f]{64}', profile['SourceSha256']), 'registry provenance shape')
        require(profile['SourceSha256'] == NAMED_SOURCES[target], 'named constraint recommendation hash mismatch')
        rules = profile['Rules']
        require(isinstance(rules, list) and 1 <= len(rules) <= 2000, 'rule bound')
        seen = set()
        for rule in rules:
            require(rule['Kind'] in {'production', 'WFC', 'VC', 'NSC'} and
                    all(isinstance(rule[k], str) and 0 < len(rule[k]) <= 512 for k in ('Key', 'Name', 'Anchor')),
                    'invalid rule')
            require((rule['Kind'], rule['Key']) not in seen, 'duplicate rule')
            seen.add((rule['Kind'], rule['Key']))
            require(bool(re.fullmatch(r'[1-9][0-9]*[a-z]?', rule['Key'])) if rule['Kind'] == 'production'
                    else rule['Key'] == rule['Anchor'], 'invalid registry key')
        productions = {r['Key'] for r in rules if r['Kind'] == 'production'}
        indexed = []
        for ordinal, case in enumerate(cases, 1):
            require(case['Ordinal'] == ordinal, 'ordinal drift')
            sha = case['InputSha256']
            require(sha is None or (bool(re.fullmatch('[0-9a-f]{64}', sha)) and sha in snapshot_hashes),
                    'input hash absent from verified snapshot assertion')
            validate_case_status(case, target)
            indexed.append({'Id': case['Id'], 'Attributes': case['Attributes'],
                            'Citation': citation(case['Attributes'], target, productions),
                            'CuratedFixtureEvidence': curated(case, target, rules),
                            'Observation': {k: case[k] for k in ('Status', 'ExecutionStatus', 'InputSha256',
                                                               'CoverageStatus', 'CoverageReason', 'Reason')},
                            **({'ProductionEvaluation': case['ProductionEvaluation']} if candidate else {})})
        output.append({'Id': target, 'RecommendationUri': uri, 'SourceSha256': profile['SourceSha256'],
                       'Rules': [dict(r, ExplicitCitationIds=[c['Id'] for c in indexed
                                  if r['Kind'] == 'production' and r['Key'] in c['Citation']['ExactRuleKeys']],
                                  CuratedFixtureIds=[c['Id'] for c in indexed if any(
                                      e['Kind'] == r['Kind'] and e['Key'] == r['Key']
                                      for e in c['CuratedFixtureEvidence'])])
                                 for r in rules], 'Cases': indexed})
    return {'SchemaVersion': 1, 'Claim': 'Corpus citations and supplied matrix observations only; no conformance claim. '
            'Production citations do not establish WFC/VC/NSC evidence. Provenance flags are input assertions, '
            'not independent source/binary authentication. Shared execution is not independent rule testing.',
            'EngineIdentity': identity, 'ProcessingAxes': axes, 'Profiles': output,
            **({'RoutingContract': matrix['RoutingContract'],
                'EngineLabelSemantics': matrix['EngineLabelSemantics']} if current else {}),
            **({'ProductionPolicy': matrix['ProductionPolicy'],
                'ProductionStructuredOutcomes': matrix['ProductionStructuredOutcomes'],
                'Baseline': matrix['Baseline'], 'ArchiveBinding': binding} if candidate else {})}


def evidence_summary(profile):
    """Summarize only build()'s validated Cases/Rules, without reclassifying observations."""
    counts = {}
    errors = {'fail': [], 'harness-error': []}
    for case in profile['Cases']:
        status = case['Observation']['Status']
        bucket = counts.setdefault(status, {'WithCuratedFixtureEvidence': 0,
                                            'WithoutCuratedFixtureEvidence': 0})
        bucket['WithCuratedFixtureEvidence' if case['CuratedFixtureEvidence']
               else 'WithoutCuratedFixtureEvidence'] += 1
        if status in errors:
            errors[status].append(case['Id'])
    return {'StatusCounts': [dict(Status=status, **counts[status]) for status in sorted(counts)],
            'FailIds': errors['fail'], 'HarnessErrorIds': errors['harness-error'],
            'RulesWithoutCuratedFixtureIds': [
                {'Kind': rule['Kind'], 'Key': rule['Key']}
                for rule in sorted(profile['Rules'], key=lambda r: (r['Kind'], r['Key']))
                if not rule['CuratedFixtureIds']]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('matrix', 'registry', 'output'):
        parser.add_argument('--' + name, required=True, type=Path)
    parser.add_argument('--archive', type=Path,
                        help='pinned original ZIP member binding; mandatory for candidate reports')
    parser.add_argument('--fixture-outputs', action='store_true',
                        help='bind historical OUTPUT identities for reviewed static fixtures; requires --archive')
    parser.add_argument('--evidence-summary', action='store_true',
                        help='summarize supplied observations by curated fixture presence; no conformance claim')
    args = parser.parse_args()
    if args.fixture_outputs and args.archive is None:
        parser.error('--fixture-outputs requires --archive')
    matrix, matrix_hash = load(args.matrix)
    registry, registry_hash = load(args.registry)
    report = build(matrix, registry, archive=args.archive, fixture_outputs=args.fixture_outputs)
    if args.evidence_summary:
        for profile in report['Profiles']:
            profile['EvidenceSummary'] = evidence_summary(profile)
    if args.archive is not None and 'ArchiveBinding' not in report:
        report['ArchiveBinding'] = bind_archive(matrix, args.archive, fixture_outputs=args.fixture_outputs)
    report['Inputs'] = {'MatrixSha256': matrix_hash, 'RegistrySha256': registry_hash}
    raw = encode(report) + b'\n'
    require(len(raw) <= OUTPUT_LIMIT, 'output size limit')
    with args.output.open('xb') as stream:
        stream.write(raw)


if __name__ == '__main__':
    try:
        main()
    except (ValueError, KeyError, TypeError, OSError, RecursionError, RuntimeError,
            zipfile.BadZipFile) as error:
        raise SystemExit('rule-index: ' + str(error)[:300])
