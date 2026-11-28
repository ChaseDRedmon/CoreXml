#!/usr/bin/env python3
"""Opt-in finite compiled-CLI regression; standard library only.

Run with Python isolation (no SDK/build/download is performed):
  python3 -I verify-dtd-validation.py --host /absolute/dotnet \
    --dll /absolute/XmlConformance.dll --zip /absolute/original.zip \
    --evidence /absolute/new-evidence-directory

Only run against a trusted, previously compiled CLI. The synthetic HTTPS URIs
in its reports are resolver identities, not permission to access the network.
This is a finite tool regression, not XML certification or a production test.
"""
import argparse
import base64
import hashlib
import json
import re
from pathlib import Path
import subprocess
import sys
import zipfile

ARCHIVE_HASH = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
PINS = (
    ('valid-sa-078', 'xmlconf/xmltest/valid/sa/078.xml', 100,
     '7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3'),
    ('o-p08fail1', 'xmlconf/oasis/p08fail1.xml', 187,
     '1109ee86b5a0766b850842566d6714b72fc72bd785526fe45440c4cbfb8c3244'),
    ('valid-ext-sa-001', 'xmlconf/xmltest/valid/ext-sa/001.xml', 93,
     '4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f'),
    ('valid-ext-sa-001', 'xmlconf/xmltest/valid/ext-sa/001.ent', 6,
     '88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142'),
    ('id08', 'xmlconf/sun/invalid/id08.xml', 211,
     '3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a'),
    ('id09', 'xmlconf/sun/invalid/id09.xml', 262,
     'dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f'),
)
PINS += (
    ('ibm-invalid-P56-ibm56i01.xml', 'xmlconf/ibm/invalid/P56/ibm56i01.xml', 370,
     '26aa4b7221163e858604ae1f81168a5090d09e1f8b2b0b79c675d56660690d51'),
    ('ibm-invalid-P56-ibm56i02.xml', 'xmlconf/ibm/invalid/P56/ibm56i02.xml', 459,
     '93ba9ec9570ccbe50f1354ca81dffeeafe713555446209fe273cdbfc03d9ba9c'),
    ('ibm-valid-P56-ibm56v04.xml', 'xmlconf/ibm/valid/P56/ibm56v04.xml', 467,
     '19e29d15159b30acc0b2f2f1359e4de53b6ebdfe43972884d8efef888a9eb6f0'),
)
PINS += (
    ('sa01', 'xmlconf/sun/valid/sa01.xml', 258,
     '777ee7b988f8c61b4732802c9c9537322ea92656bafafb3ec3fb0f9059a2738b'),
)
PINS += (
    ('valid-sa-091', 'xmlconf/xmltest/valid/sa/091.xml', 181,
     'c0747b2aa09bbb96d70b03bfba6a9585e32b61492a4fa2c858d5d4439f0b3278'),
)
PINS += (
    ('ibm-valid-P54-ibm54v01.xml', 'xmlconf/ibm/valid/P54/ibm54v01.xml', 1857,
     'dec5604c178f9f1bb6be67d72c6bd3d07cf555e1fa4d0a281cd19aed32472370'),
)
PINS += (
    ('valid-not-sa-007', 'xmlconf/xmltest/valid/not-sa/007.xml', 46,
     '8d7dfd7e48e0137737b830e16c37633e1993b770fddbf0259ff8cf2514367511'),
    ('valid-not-sa-007', 'xmlconf/xmltest/valid/not-sa/007.ent', 56,
     'cf4639ae052de30278cf41f5f15f6e4f1b8f73fec3934061ddeda1ce66bdf851'),
    ('valid-not-sa-005', 'xmlconf/xmltest/valid/not-sa/005.xml', 48,
     '0b1a5f842a0debc4f027c3e16662a9e19a5bfa053f554ffb73ff3e92fca879a8'),
    ('valid-not-sa-005', 'xmlconf/xmltest/valid/not-sa/005-1.ent', 61,
     '40fdf576937b66e503d956146747fcac69fc7f50e23ed4af7a3a4169ae908113'),
    ('valid-not-sa-005', 'xmlconf/xmltest/valid/not-sa/005-2.ent', 30,
     'ed6b0fb3986c93740daaffb2d8a85bb8dfca17b644869d1823991dbcfaf0384b'),
)
PINS += (
    ('ibm-invalid-P32-ibm32i01.xml', 'xmlconf/ibm/invalid/P32/ibm32i01.xml', 434,
     'cb07173bc18c649c7ea949f2ec15b96ddcff3175fa90e6004bbb303a6c1fc3b0'),
    ('ibm-invalid-P32-ibm32i01.xml', 'xmlconf/ibm/invalid/P32/ibm32i01.dtd', 45,
     '64e55647c7ac58ac8a735caa4ccc2eac9f797de71aacfddd33577dbb864d1ce1'),
    ('ibm-invalid-P32-ibm32i03.xml', 'xmlconf/ibm/invalid/P32/ibm32i03.xml', 416,
     '948502a42d43a8021639d2bb860125ef90a53518e2eeaef5274f0d53e7acf99e'),
    ('ibm-invalid-P32-ibm32i03.xml', 'xmlconf/ibm/invalid/P32/ibm32i03.dtd', 40,
     '81b43cb8c44ebec3f9a869bdeea2ba26120008837e1c3536e9ecc5818be7cbd9'),
)
PINS += (
    ('ibm-invalid-P32-ibm32i04.xml', 'xmlconf/ibm/invalid/P32/ibm32i04.xml', 493,
     'b5abd4e775d8e021478a075a01266184712d6059107b78105c2feeed6fa3fabe'),
    ('ibm-invalid-P32-ibm32i04.xml', 'xmlconf/ibm/invalid/P32/ibm32i04.dtd', 83,
     'cbe06e79bc8723d5d24fbbb6544b509c6e5191506babae0d31981a759d051654'),
)
P49_ID = 'ibm-invalid-P49-ibm49i01.xml'
P49_MEMBER = 'xmlconf/ibm/invalid/P49/ibm49i01.dtd'
P49_DTD_SHA256 = 'c901bd03f969cde24ceb93e67bea2cc78fba62d21ff6d345d3b818efc4c70f6a'
PINS += (
    (P49_ID, 'xmlconf/ibm/invalid/P49/ibm49i01.xml', 226,
     '661c2dbd6832dc4af639b95173619b7e9588bf0e82520f1cc3e8b2dcf8c4aa59'),
    (P49_ID, P49_MEMBER, 241, P49_DTD_SHA256),
    ('id05', 'xmlconf/sun/invalid/id05.xml', 182,
     '64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a'),
)
P60_ID = 'ibm-invalid-P60-ibm60i02.xml'
P60_RULE = ('XML 1.0 Fifth Edition section 3.3.2, VC: Fixed Attribute Default '
            '(https://www.w3.org/TR/2008/REC-xml-20081126/#FixedAttr)')
P60_OMITTED = (423, 'cfc4f8e417b93c554f40906259b595b37f83e6d25d14a02983d45b8d7171e7e1')
ID04_RULE = ('XML 1.0 Fifth Edition section 3.3.1, VC: ID Attribute Default '
             '(https://www.w3.org/TR/2008/REC-xml-20081126/#id-default); '
             'section 3, VC: Element Valid '
             '(https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid)')
ID04_PINS = {
    'Syntax': (150, 'dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d'),
    'DefaultOnly': (153, '1f2b08009a10393240f09647e3a42ce378b0b43826ab36ce9ad203d775e101f4'),
    'RootOnly': (174, 'fdbb1bad54c0cb533fe1d36bd0eaa9b368028f2c6912ee6c46e98cf4cd2aec0f'),
    'Both': (177, 'f200f5644963565590556836827d0408ee0555201e52ba1b24ca732be5fc6b81'),
}
PINS += (('id04', 'xmlconf/sun/invalid/id04.xml', *ID04_PINS['Syntax']),)
PINS += ((P60_ID, 'xmlconf/ibm/invalid/P60/ibm60i02.xml', 443,
          'b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9'),)
P58_IDS = ('ibm-invalid-P58-ibm58i01.xml', 'ibm-invalid-P58-ibm58i02.xml')
P58_RULE = ('XML 1.0 Fifth Edition section 3.3.1, VC: Notation Attributes '
            '(https://www.w3.org/TR/2008/REC-xml-20081126/#notatn)')
PINS += (
    (P58_IDS[0], 'xmlconf/ibm/invalid/P58/ibm58i01.xml', 560,
     '0c8573d3eb53d4f55a70744ed0dc96a94776d7898b807c52afc67931be2b615d'),
    (P58_IDS[1], 'xmlconf/ibm/invalid/P58/ibm58i02.xml', 547,
     '33f8c0dc09df4f6119aab7183f73e5fa7103bff0b50b3ea1b03b08a033894c00'),
)
REPAIRS = {
    P58_IDS[0]: (b'<blob content-encoding = "raw">', b'<blob content-encoding = "base64">',
                 '33b6dc6ed16a3be4f3dbf6d4123de32b61788e70db6718c3be4ab6e2aadd3c80'),
    P58_IDS[1]: (b' <!ATTLIST blob',
                 b' <!NOTATION raw SYSTEM "raw">\r\n <!NOTATION ascii SYSTEM "ascii">\r\n <!ATTLIST blob',
                 'a10def18e01cc6ad62820f5d3727dd15b26d66e1f91890c1d850d55ec7f12be6'),
    P60_ID: (b'<one chapter="JavaBeans">', b'<one chapter="Introduction">',
             'f7f50417d64bd4c474bbf93e40c1db5777e7a0fbb80b8c0de27d6714308be9b1'),
    'id05': (b'#FIXED "x23"', b'#IMPLIED',
             'a5d61daf084ef3c7443217adbcc6491332bbf47f85d7519eae9cebe9bd0a09f0'),
    P49_ID: (b'<!ENTITY % choice1 "(a|b">\r\n<!ENTITY % choice2 "|c)">',
             b'<!ENTITY % choice1 "(a|b|c)">\r\n<!ENTITY % choice2 "">',
             '4315834c2623bb4b216d5ab58854a41d476e4c73995c02607d1a182562b4bd85'),
    'ibm-invalid-P32-ibm32i04.xml': (
        b'</a> <b/>\r\n<c/>\r\n\r\n</animal>', b'</a><b/><c/></animal>',
        'e2b034fda7aa64e810445050cad6bbbb4a8cf1fa0333506aba005925eec4f020'),
    'ibm-invalid-P32-ibm32i01.xml': (b'<animal/>', b'<animal color="yellow"/>',
        '2efaa789fec3c848a70b3bc596644815dc35f73a6287db387d0c85db7e8b8e40'),
    'ibm-invalid-P32-ibm32i03.xml': (
        b'class="   NMTOKEN_with_leading_and_trailing_space\t "',
        b'class="NMTOKEN_with_leading_and_trailing_space"',
        'bf91c1f16c19996489649da304a4844c45c7fc1e4753ce5d4727129fc784fca7'),
    'ibm-invalid-P56-ibm56i01.xml': (b'UniqueName = "@c999"', b'UniqueName = "Ac999"',
        'd5169ef34ded5ec528cbb9b9576d9b9c4d9ca175f4db439bc60ca9592cdf02fd'),
    'ibm-invalid-P56-ibm56i02.xml': (b'<b attr = "Ac999">', b'<b attr = "BC999">',
        '1369b317405ae4ae329d747deb0c8167db189b582b03c69a65a7ff29b8cef38e'),
    'o-p08fail1': (b'att=""', b'att="token"',
                   '19a5e70db8020198da7b0be2882eda285e0d8a57c99ee6371eadc4e45ff9d579'),
    'id08': (b'<root idref="d36d">', b'<root id="d36d" idref="d36d">',
             '525710673d6d002cb04bed2050f517404a21196097017f6698ad0183db41c6cf'),
    'id09': (b'<root idrefs="d36 ee38">', b'<root id="ee38" idrefs="d36 ee38">',
             '77dbfa6e1a4b9ae55a416dfd56883231a77069c855d1c372796dff9042e36426'),
}

# Independent original-byte identities; no producer import or renderer-derived oracle.
NEW_PINS = (
    ('valid-sa-069', 'xmlconf/xmltest/valid/sa/069.xml', 93, '66e4c40d6eda52f783783480d85929f3bc145fdb4f059d159c70a707d6b720d2'),
    ('rmt-e2e-24', 'xmlconf/eduni/errata-2e/E24.xml', 96, '39682dc4e8210578ec916631d05867c0154e256f49718ab1c2ccf543cc718174'),
    ('rmt-e2e-2a', 'xmlconf/eduni/errata-2e/E2a.xml', 84, '8b7c9dc1fb615accc8e8af901de6714398dd2440fded8ba7e8af13a2004b974f'),
    ('rmt-e2e-2b', 'xmlconf/eduni/errata-2e/E2b.xml', 137, '91a6613350270bd29faac8c40f584dec935bc738bd7fa4017a1f8cec4c821552'),
    ('rmt-e2e-15e', 'xmlconf/eduni/errata-2e/E15e.xml', 92, '05482fd04cd5644212186a938e3fa058f87fbdb98fb1026f7c454b0876820b3b'),
    ('rmt-e2e-15f', 'xmlconf/eduni/errata-2e/E15f.xml', 96, '2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e'),
    ('rmt-e2e-15g', 'xmlconf/eduni/errata-2e/E15g.xml', 70, '5f3a35757058984efb8d664c9d3a7d13c9fcb998d0f7968a9ea575d46bffafdc'),
    ('rmt-e2e-15h', 'xmlconf/eduni/errata-2e/E15h.xml', 100, 'a6fc844add6b6483a3108fde489e64f1f1475b69764b600a02ae81362cf32003'),
    ('rmt-e2e-9a', 'xmlconf/eduni/errata-2e/E9a.xml', 193, '9d506f065f8d84998201c4d1e0b0c22e85e0815bdfe352bf8c72bf540b85e7d3'),
    ('rmt-e2e-9b', 'xmlconf/eduni/errata-2e/E9b.xml', 184, 'ab2d9ef48f4e3d788cbb07dc48a40bb5824db19b1dc86d0c496148d236c13211'),
)
PINS += NEW_PINS
REPAIRS.update({
    'rmt-e2e-2a': (b'(one|one)', b'(one)', '8ac1c50298328a403e2c7457fbd18905682fcef7eb9bc657775e74b18c7d27ea'),
    'rmt-e2e-2b': (b'(one|one)', b'(one)', 'd8a0305709aefde0fafad1ebf4c107abf91d0da0f5a9370ae0b310fa0eadcf0f'),
    'rmt-e2e-15g': (b'&#32;', b' ', '83801d4fe936233e72a6ce4c47452dd8fc9b46fea4399bf1e68c754c7530f52b'),
    'rmt-e2e-15h': (b'&#38;#32;', b'&#32;', '2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e'),
    'rmt-e2e-9b': (b'ENTITY "7"', b'ENTITY "undeclared"', '9d506f065f8d84998201c4d1e0b0c22e85e0815bdfe352bf8c72bf540b85e7d3'),
})
NEW_ERRORS = (0, 0, 1, 1, 0, 0, 1, 1, 0, 1)
REC = 'https://www.w3.org/TR/2008/REC-xml-20081126/'
NEW_RULES = {
    'valid-sa-069': f'XML 1.0 Fifth Edition section 4.7 [82] NotationDecl and [83] PublicID ({REC}#Notations)',
    'rmt-e2e-24': f'XML 1.0 Fifth Edition section 2.4, [14] CharData ({REC}#syntax); Second Edition erratum E24',
    'rmt-e2e-2a': f'XML 1.0 Fifth Edition section 3.3.1, [59] Enumeration, VC: No Duplicate Tokens ({REC}#NoDuplicateTokens); Second Edition erratum E2',
    'rmt-e2e-2b': f'XML 1.0 Fifth Edition section 3.3.1, [58] NotationType, VC: No Duplicate Tokens ({REC}#NoDuplicateTokens); Second Edition erratum E2',
    **{f'rmt-e2e-15{s}': f'XML 1.0 Fifth Edition section 3.2, children content model, VC: Element Valid ({REC}#elementvalid); Second Edition erratum E15' for s in 'efgh'},
    **{f'rmt-e2e-9{s}': f'XML 1.0 Fifth Edition section 3.3.2, VC: Attribute Default Value Syntactically Correct ({REC}#defattrvalid); Second Edition erratum E9' for s in 'ab'},
}
NEW_FORMS = {
    'valid-sa-069': b"<!DOCTYPE doc [\n<!NOTATION n PUBLIC 'whatever'>\n]>\n<doc></doc>",
    'rmt-e2e-24': b'<foo>You can use ]]&gt; or ]]&gt;</foo>',
}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def result(row, identity, expected, errors=0, classification='schema-validity', status='pass',
           native_missing_location=False):
    for key, value in dict(Id=identity, Expected=expected, Status=status,
                           Stage='complete', Classification=classification,
                           Eof=True, ValidityErrors=errors, Detail='').items():
        require(type(row[key]) is type(value) and row[key] == value,
                f'{identity}: {key}: {row[key]!r} != {value!r}')
    diagnostics = row['Diagnostics']
    require(len(diagnostics) == errors, f'{identity}: diagnostic count')
    for diagnostic in diagnostics:
        # Only the original native E9b comparison admits this exact raw missing-location state.
        # It is not positive diagnostic-location evidence; controls use the strict default.
        missing = (native_missing_location and identity == 'rmt-e2e-9b' and errors == 1
                   and diagnostic == dict(Severity='Error',
                       Message="The default value of 'bar' attribute is invalid according to its datatype.",
                       Line=0, Position=0)
                   and type(diagnostic['Line']) is int and type(diagnostic['Position']) is int)
        require(diagnostic['Severity'] == 'Error' and diagnostic['Message']
                and ((diagnostic['Line'] > 0 and diagnostic['Position'] > 0) or missing),
                f'{identity}: validity error diagnostic')


def authenticate(path):
    require(path.stat().st_size == 1574648 and digest(path.read_bytes()) == ARCHIVE_HASH,
            'Pinned archive identity')
    authentication, repaired_hashes = [], {}
    with zipfile.ZipFile(path) as source:
        for member, length, sha in (
            ('xmlconf/xmlconf.xml', 3505, 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52'),
            ('xmlconf/testcases.dtd', 5834, '744e7883f048444f77a4b2490281a022c3e50106764d2353109bdfdd8847d2fd'),
            ('xmlconf/xmltest/xmltest.xml', 80073, 'f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102'),
            ('xmlconf/oasis/oasis.xml', 51553, '9c64aa65bf4a63a19691e9eb0f0536910e8c72c366d72d77113b942574ec7638'),
            ('xmlconf/ibm/ibm_oasis_invalid.xml', 18805, '1ea2a220ad9c1ffdb54bdc95d7857c3f0138d46a9cf1615cd91197f8b036399b'),
            ('xmlconf/ibm/ibm_oasis_valid.xml', 42070, '821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f'),
            ('xmlconf/sun/sun-valid.xml', 6144, 'b6cc3e8f8d074b866118fa8ec539f125730ae5a6c577c28ae653421e1f2ca819'),
            # Historical OUTPUT is authenticated separately, never a dependency or OUTPUT3 oracle.
            ('xmlconf/sun/valid/out/sa01.xml', 156, '2dcda68d49c95653c74161aa6f51a71e1a24f63b99dfd8aef18665e369607bb4'),
            ('xmlconf/xmltest/valid/sa/out/091.xml', 78, 'ee16ad8c52f9962cba4e388546d63de7c45c6e79f12aa322b1597544822cb5a9'),
            ('xmlconf/ibm/valid/P54/out/ibm54v01.xml', 660,
             '1ebe45f5fb5036e72f31ae46d67ca23b4d60c2a4de6b2bfad2b1a8354584a004'),
            ('xmlconf/xmltest/valid/not-sa/out/007.xml', 19,
             '47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078'),
            ('xmlconf/xmltest/valid/not-sa/out/005.xml', 19,
             '47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078'),
            ('xmlconf/eduni/errata-2e/errata2e.xml', 8543,
             'e0b9d33d9e7785e905c26f07ebccfc0091d92453528730c25bd9aa58e3c762ee'),
            ('xmlconf/xmltest/valid/sa/out/069.xml', 62,
             'c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007'),
            ('xmlconf/sun/sun-invalid.xml', 15563, '4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132'),
        ):
            require(source.namelist().count(member) == 1, f'Unique catalog: {member}')
            data = source.read(member)
            require(len(data) == length and digest(data) == sha, f'Catalog pin: {member}')
        for identity, member, length, sha in PINS:
            require(source.namelist().count(member) == 1, f'Duplicate/missing {member}')
            require(source.getinfo(member).file_size == length, f'Length: {member}')
            data = source.read(member)
            require(len(data) == length and digest(data) == sha, f'Pin: {member}')
            authentication.append(dict(Case=identity, Member=member, Bytes=length, Sha256=sha))
            if identity in REPAIRS and (member == P49_MEMBER if identity == P49_ID
                                        else member.endswith('.xml')):
                target, replacement, pinned = REPAIRS[identity]
                require(data.count(target) == 1, 'Repair target not unique')
                repaired = data.replace(target, replacement)
                if identity == 'id05':
                    require(len(repaired) == 178 and b'<!ELEMENT root ANY>' in repaired
                            and b'id2\tID\t#IMPLIED' in repaired
                            and repaired.endswith(b'<root/>\n\n\n'),
                            'id05: unchanged root, ID type and instance')
                sha = digest(repaired)
                require(pinned is None or sha == pinned, 'Independent repair hash')
                repaired_hashes[identity] = sha
        catalog = source.read('xmlconf/xmltest/xmltest.xml')
        entry = (b'<TEST TYPE="valid" ENTITIES="none" ID="valid-sa-091"\n'
                 b'\tURI="valid/sa/091.xml" SECTIONS="3.3.1"\n'
                 b'\tOUTPUT="valid/sa/out/091.xml">')
        require(catalog.count(entry) == 1, 'Unique original xmltest valid-sa-091 catalog entry')
        for number, section in (('007', '3.3 [52]'), ('005', '4.1 [69]')):
            entry = (f'<TEST TYPE="valid" ENTITIES="both" ID="valid-not-sa-{number}"\n'
                     f'\tURI="valid/not-sa/{number}.xml" SECTIONS="{section}"\n'
                     f'\tOUTPUT="valid/not-sa/out/{number}.xml">').encode()
            require(catalog.count(entry) == 1, 'Unique original external-default catalog entry')
        catalog = source.read('xmlconf/sun/sun-invalid.xml')
        require(len(catalog) == 15563 and digest(catalog) ==
                '4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132',
                'Original Sun catalog identity')
        for identity in ('id08', 'id09', 'id05', 'id04'):
            entry = (f'<TEST URI="invalid/{identity}.xml" ID="{identity}" '
                     'SECTIONS="3.3.1" TYPE="invalid">').encode()
            require(catalog.count(entry) == 1, 'Unique original catalog entry')
        original = source.read('xmlconf/sun/invalid/id04.xml')
        require(original.count(b'"x23"') == 1
                and original.count(b'<!DOCTYPE root [\n') == 1,
                'id04: unique repair targets')
        default = original.replace(b'"x23"', b'#IMPLIED')
        root = original.replace(b'<!DOCTYPE root [\n', b'<!DOCTYPE root [\n    <!ELEMENT root ANY>\n')
        both = root.replace(b'"x23"', b'#IMPLIED')
        for name, data in (('Syntax', original), ('DefaultOnly', default),
                           ('RootOnly', root), ('Both', both)):
            require((len(data), digest(data)) == ID04_PINS[name], 'id04: independent derived pin')
        defaults = source.read('xmlconf/testcases.dtd')
        require(b'ENTITIES    \t(both|none|parameter|general)   "none"' in defaults
                and b'"XML1.0"' in defaults, 'Catalog defaults')
        catalog = source.read('xmlconf/sun/sun-valid.xml')
        entry = (b'<TEST URI="valid/sa01.xml" ID="sa01" TYPE="valid" SECTIONS="2.9 [32]"\n'
                 b'\tOUTPUT="valid/out/sa01.xml">')
        require(catalog.count(entry) == 1, 'Unique original Sun sa01 catalog entry')
        for identity, member, _, _ in PINS[6:9]:
            kind = 'invalid' if identity.startswith('ibm-invalid-') else 'valid'
            catalog = source.read(f'xmlconf/ibm/ibm_oasis_{kind}.xml')
            uri = member.removeprefix('xmlconf/ibm/')
            entry = (f'<TEST URI="{uri}" TYPE="{kind}" ID="{identity}" '
                     f'ENTITIES="none" SECTIONS="3.3.1" OUTPUT="{kind}/P56/out/{Path(member).name}">').encode()
            require(catalog.count(entry) == 1, 'Unique original IBM catalog entry')
        catalog = source.read('xmlconf/ibm/ibm_oasis_valid.xml')
        # The actual catalog has no OUTPUT attribute for this case.
        entry = (b'<TEST URI="valid/P54/ibm54v01.xml" TYPE="valid" '
                 b'ID="ibm-valid-P54-ibm54v01.xml" ENTITIES="none" SECTIONS="3.3.1">')
        require(catalog.count(entry) == 1, 'Unique original IBM P54 catalog entry')
        catalog = source.read('xmlconf/ibm/ibm_oasis_invalid.xml')
        for number in ('01', '03', '04'):
            entry = (f'<TEST URI="invalid/P32/ibm32i{number}.xml" TYPE="invalid" '
                     f'ID="ibm-invalid-P32-ibm32i{number}.xml" ENTITIES="parameter" '
                     f'SECTIONS="2.9" OUTPUT="invalid/P32/out/ibm32i{number}.xml">').encode()
            require(catalog.count(entry) == 1, 'Unique original IBM P32 catalog entry')
        entry = (b'<TEST URI="invalid/P49/ibm49i01.xml" TYPE="invalid" '
                 b'ID="ibm-invalid-P49-ibm49i01.xml" ENTITIES="parameter" '
                 b'SECTIONS="3.2.1" OUTPUT="invalid/P49/out/ibm49i01.xml">')
        require(catalog.count(entry) == 1, 'Unique original IBM P49 catalog entry')
        entry = (b'<TEST URI="invalid/P60/ibm60i02.xml" TYPE="invalid" '
                 b'ID="ibm-invalid-P60-ibm60i02.xml" ENTITIES="none" SECTIONS="3.3.2" '
                 b'OUTPUT="invalid/P60/out/ibm60i02.xml">')
        require(catalog.count(entry) == 1 and b'OUTPUT3' not in entry,
                'Unique original IBM P60 catalog entry with OUTPUT, not OUTPUT3')
        for number, identity in zip(('01', '02'), P58_IDS):
            entry = (f'<TEST URI="invalid/P58/ibm58i{number}.xml" TYPE="invalid" '
                     f'ID="{identity}" ENTITIES="none" SECTIONS="3.3.1" '
                     f'OUTPUT="invalid/P58/out/ibm58i{number}.xml">').encode()
            require(catalog.count(entry) == 1, 'Unique original IBM P58 catalog entry')
        catalog = source.read('xmlconf/eduni/errata-2e/errata2e.xml')
        for identity, member, _, _ in NEW_PINS[1:]:
            suffix = member.rsplit('/', 1)[1]
            section = 'E' + re.match(r'E([0-9]+)', suffix)[1]
            category = 'invalid' if identity in REPAIRS else 'valid'
            entry = (f'<TEST RECOMMENDATION="XML1.0-errata2e" SECTIONS="{section}" '
                     f'URI="{suffix}" ID="{identity}" TYPE="{category}">').encode()
            require(catalog.count(entry) == 1, 'Exact original errata catalog entry')
        require(source.read('xmlconf/xmltest/xmltest.xml').count(
            b'<TEST TYPE="valid" ENTITIES="none" ID="valid-sa-069"\n'
            b'\tURI="valid/sa/069.xml" SECTIONS="4.7"\n'
            b'\tOUTPUT="valid/sa/out/069.xml">') == 1, 'Original 069 catalog identity')
        original = source.read('xmlconf/ibm/invalid/P60/ibm60i02.xml')
        target, replacement, _ = REPAIRS[P60_ID]
        require(original.count(target) == 1, 'P60 unique instance target')
        omitted = original.replace(target, b'<one>')
        require((len(omitted), digest(omitted)) == P60_OMITTED,
                'P60 independent omission pin')
    return authentication, repaired_hashes


NATIVE_MISSES = ('rmt-e2e-15g', 'rmt-e2e-15h')


def validate_report(report, authentication, repaired_hashes, native_comparison=False):
    for key, value in dict(Mode='finite-pinned-dtd-validation', Stage='complete',
                           Failure=None, FailureClassification=None, Authenticated=True,
                           ArchiveSha256=ARCHIVE_HASH, Authentication=authentication).items():
        require(report[key] == value, f'report: {key}')
    def no_pairs(value):
        if isinstance(value, dict):
            require('NonvalidatingOriginal' not in value, 'No recursive/legacy paired fields')
            for child in value.values():
                no_pairs(child)
        elif isinstance(value, list):
            for child in value:
                no_pairs(child)
    no_pairs(report)
    rows = report['Results']
    require([r['Id'] for r in rows] == ['valid-sa-078', 'o-p08fail1', 'valid-ext-sa-001', 'id08', 'id09',
            'ibm-invalid-P56-ibm56i01.xml', 'ibm-invalid-P56-ibm56i02.xml',
            'ibm-valid-P56-ibm56v04.xml', 'sa01', 'valid-sa-091', 'ibm-valid-P54-ibm54v01.xml',
            'valid-not-sa-007', 'valid-not-sa-005',
            'ibm-invalid-P32-ibm32i01.xml', 'ibm-invalid-P32-ibm32i03.xml',
            'ibm-invalid-P32-ibm32i04.xml', P49_ID, 'id05', 'id04', P60_ID, *P58_IDS,
            *[pin[0] for pin in NEW_PINS]], 'Exact ordered thirty-two-case set; prior twenty-two retained')
    for row, errors in zip(rows, (0, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 1, 1, 3, 1, 1, 2, 1, 1, 2) + NEW_ERRORS):
        # P32 i04 has three direct element-content whitespace groups; the
        # three-error expectation remains subject to the compiled gate.
        native_miss = native_comparison and row['Id'] in NATIVE_MISSES and row['Status'] == 'fail'
        observed_errors = 0 if native_miss else errors
        result(row, row['Id'], 'invalid' if errors or native_miss else 'valid', observed_errors,
               status='fail' if native_miss else 'pass',
               native_missing_location=native_comparison and row['Id'] == 'rmt-e2e-9b')
    require(rows[0]['Controls'] is None and rows[2]['Controls'] is None, 'Unexpected controls')
    require(rows[7]['Controls'] is None, 'Independent valid original has no derived controls')
    require(rows[8]['Controls'] is None and rows[8]['Requests'] == [],
            'sa01: original valid row has no controls or resolver requests')
    require(rows[9]['Controls'] is None and rows[9]['Requests'] == [],
            'valid-sa-091: original valid row has no controls or resolver requests')
    require(rows[10]['Controls'] is None and rows[10]['Requests'] == [],
            'IBM P54: original valid row has no controls or resolver requests')
    for ordinal, pins in ((11, PINS[13:14]), (12, PINS[15:17])):
        row = rows[ordinal]
        require(row['Controls'] is None, f"{row['Id']}: unexpected controls")
        require(row['DefaultAttribute'] == dict(Name='a1', Value='v1', IsDefault=True)
                and type(row['DefaultAttribute']['IsDefault']) is bool,
                f"{row['Id']}: actual default attribute evidence")
        require(row['Requests'] == [
            dict(Uri=f'https://dtd-fixture-{ordinal}.invalid/{member}',
                 Status='served-authenticated-bytes', Bytes=length, Sha256=sha)
            for _, member, length, sha in pins],
            f"{row['Id']}: exact ordered case-scoped dependency requests")
    for row in rows[:11]:
        require(row.get('DefaultAttribute') is None, 'Unexpected default evidence on old row')
    excluded = [rows[7]]
    require(rows[0]['Requests'] == [], 'Unexpected resolver requests')
    for row in (rows[1], rows[3], rows[4], rows[5], rows[6], rows[17]):
        identity = row['Id']
        controls = row['Controls']
        target, replacement, _ = REPAIRS[identity]
        require(controls['Repair'] == 'Only ' + target.decode() + ' -> ' +
                replacement.decode() + '; derived bytes, not a corpus member'
                and controls['RepairedSha256'] == repaired_hashes[identity],
                'Exact single-rule repair')
        result(controls['Syntax'], identity, 'valid', classification='nonvalidating-syntax')
        result(controls['Repaired'], identity, 'valid')
        require(controls['Syntax']['Controls'] is None and controls['Repaired']['Controls'] is None,
                'Unexpected nested controls')
        excluded.extend((row, controls['Syntax'], controls['Repaired']))
    for row in excluded:
        require(row['Requests'] == [], f"{row['Id']}: unexpected resolver requests")
    require(rows[2]['Requests'] == [dict(
        Uri='https://dtd-fixture-2.invalid/xmlconf/xmltest/valid/ext-sa/001.ent',
        Status='served-authenticated-bytes', Bytes=6, Sha256=PINS[3][3])],
        'Exact six-byte dependency request/digest; no other requests')

    # Independent literals, not historical OUTPUT3 or renderer-generated expectations.
    for row, expected, sha in (
        # Transcribed from the internal DTD/source: root element-only whitespace
        # is omitted; all child #PCDATA LF and spaces remain (LF as &#10;).
        (rows[8], b'<root><child>&#10;    The whitespace around this element would be'
         b'&#10;    invalid as standalone were the DTD external.&#10;    </child></root>',
         'd33762b05aad88ddbaaf484d06deb25975e74f9af19be91fe48b92d7f9049b02'),
        # Source declares notation n and unparsed entity e; the ENTITY default
        # supplies a="e". Validating Third Form retains both declarations,
        # unlike the historical OUTPUT, which omits the entity declaration.
        (rows[9], b"<!DOCTYPE doc [\n<!NOTATION n SYSTEM 'http://www.w3.org/'>\n"
         b"<!ENTITY e SYSTEM 'http://www.w3.org/' NDATA n>\n]>\n<doc a=\"e\"></doc>",
         '04830e20373a9658bdbb0a8c351b19dbcec2150d8d96724fa50b00a9b6b6686d'),
        # Independently transcribed from the pinned P54 source, not OUTPUT:
        # ANY preserves root whitespace; CRLF becomes LF/decimal escapes.
        # Sort notations and unparsed entities separately; keep direct SYSTEM
        # filenames and NDATA even without parsed entity references.
        (rows[10],
         b"<!DOCTYPE root [\n"
         b"<!NOTATION UTF-8 SYSTEM 'UTF-8'>\n"
         b"<!NOTATION gif SYSTEM 'gif'>\n"
         b"<!ENTITY IBMlogo SYSTEM 'IBMlogo.gif' NDATA gif>\n"
         b"<!ENTITY xmltech SYSTEM 'xmltech.gif' NDATA gif>\n"
         b"]>\n"
         b"<root>&#10;  <a aattr1=\"a1\"> Element type a </a>&#10;  <b battr1=\"anyvalue\" battr2=\"good\" battr3=\"b1\"> Element type b </b>&#10;  <c c_reference=\"b1\"> Element type c </c>&#10;  <d d_reference=\"a1 b1\"> Element type d </d>&#10;  <e eattr1=\"xmltech\"> Element type e </e>&#10;  <f fattr1=\"xmltech IBMlogo\"> Element type f </f>&#10;  <g gattr1=\"xml4j3_0_0_EA3\"> Element type g </g>&#10;  <h hattr1=\"xml4j3_0_0_EA3 Xerces-J_1_0_1\"> Element type h </h>&#10;  <i iattr1=\"UTF-8\"> Element type i </i>&#10;  <j jattr1=\"anyvalue\" jattr2=\"good\" jattr3=\"fixed\"> Element type j </j>&#10;</root>",
         'afc9652595b27166c290006baaa61fb1dba1f77db335fa07f1f68d1680609586'),
        (rows[11], b'<doc a1="v1"></doc>',
         '47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078'),
        (rows[12], b'<doc a1="v1"></doc>',
         '47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078'),
        (rows[0], b'<doc a="v"></doc>',
         '7c3555c6e03c044543f3edef4db41e5e322b18ff1b13dcf6037e751cd38ca7f5'),
        (rows[2], b'<doc>Data&#10;</doc>',
         '592375cafd0333dce30d2590ac50ec5c0c5706ae3faff51449e35d0e0488617c'),
    ):
        require(digest(expected) == sha, 'Independent Third Form literal hash')
        require(row['ThirdForm'] == dict(
            Classification='actual-third-form-utf8',
            Detail='Bounded finite subset only; not compared to OUTPUT3.',
            Utf8Base64=base64.b64encode(expected).decode('ascii'),
            Sha256=sha, Bytes=len(expected)), f"{row['Id']}: exact Third Form bytes/hash")
    # P32 originals and both controls must retrieve the very same authenticated
    # external declaration. Neither default observations nor rendering is credit.
    for ordinal, pin in ((13, PINS[18]), (14, PINS[20]), (15, PINS[22])):
        row = rows[ordinal]
        identity = row['Id']
        _, member, length, sha = pin
        requests = [dict(Uri=f'https://dtd-fixture-{ordinal}.invalid/{member}',
                         Status='served-authenticated-bytes', Bytes=length, Sha256=sha)]
        controls = row['Controls']
        target, replacement, pinned = REPAIRS[identity]
        require(controls['Repair'] == 'Only ' + target.decode() + ' -> ' +
                replacement.decode() + '; derived bytes, not a corpus member'
                and controls['RepairedSha256'] == pinned == repaired_hashes[identity],
                'Exact standalone-preserving P32 repair')
        result(controls['Syntax'], identity, 'valid', classification='nonvalidating-syntax')
        result(controls['Repaired'], identity, 'valid')
        for witness in (row, controls['Syntax'], controls['Repaired']):
            require(witness['Requests'] == requests, f'{identity}: exact P32 DTD request')
            expected_attribute = (dict(Name='color', Value='yellow', IsDefault=witness is row)
                                  if ordinal == 13 and witness is not controls['Syntax'] else
                                  dict(Name='class', Value='NMTOKEN_with_leading_and_trailing_space', IsDefault=False)
                                  if ordinal == 14 and witness is not controls['Syntax'] else None)
            attribute = witness.get('DefaultAttribute')
            require(attribute == expected_attribute and
                    (attribute is None or type(attribute['IsDefault']) is bool),
                    'P32 actual validating attribute provenance; syntax/i04 omit')
        require(controls['Syntax']['Controls'] is None and controls['Repaired']['Controls'] is None,
                'Unexpected nested P32 controls')
        excluded.extend((row, controls['Syntax'], controls['Repaired']))
    row = rows[16]
    controls = row['Controls']
    target, replacement, pinned = REPAIRS[P49_ID]
    require(controls['Repair'] == f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member'
            and controls['RepairedMember'] == P49_MEMBER
            and controls['RepairedSha256'] == pinned == repaired_hashes[P49_ID],
            'Exact dependency-only P49 repair')
    result(controls['Syntax'], P49_ID, 'valid', classification='nonvalidating-syntax')
    result(controls['Repaired'], P49_ID, 'valid')
    for witness in (row, controls['Syntax'], controls['Repaired']):
        repaired = witness is controls['Repaired']
        require(witness['Requests'] == [dict(
            Uri=f'https://dtd-fixture-16.invalid/{P49_MEMBER}',
            Status='served-derived-repair-bytes' if repaired else 'served-authenticated-bytes',
            Bytes=241, Sha256=pinned if repaired else P49_DTD_SHA256)],
            'Exact P49 dependency receipt')
        require(witness.get('DefaultAttribute') is None, 'P49 default evidence excluded')
    require(controls['Syntax']['Controls'] is None and controls['Repaired']['Controls'] is None,
            'Unexpected nested P49 controls')
    excluded.extend((row, controls['Syntax'], controls['Repaired']))
    require(rows[17]['Controls'].get('RepairedMember') is None,
            'id05: repair must target the internal declaration in the document, not an external dependency')
    for witness in (rows[17], rows[17]['Controls']['Syntax'], rows[17]['Controls']['Repaired']):
        require(witness.get('Rule') == (
                    'XML 1.0 Fifth Edition section 3.3.1, VC: ID Attribute Default '
                    '(https://www.w3.org/TR/2008/REC-xml-20081126/#id-default)'),
                'id05: wrong rule attribution')
        require(witness.get('DefaultAttribute') is None, 'id05: unexpected default evidence')
    require(all(r.get('CompoundControls') is None for r in rows[:18]),
            'Old rows cannot claim compound controls')
    row = rows[18]
    controls = row['CompoundControls']
    require(set(controls) == set(ID04_PINS), 'id04: exact compound routes')
    witnesses = [row]
    for name, (length, sha) in ID04_PINS.items():
        proof = controls[name]
        require(set(proof) == {'Sha256', 'Bytes', 'Observation'}
                and proof['Sha256'] == sha and type(proof['Bytes']) is int
                and proof['Bytes'] == length, 'id04: exact compound pin')
        observation = proof['Observation']
        errors = int(name in ('DefaultOnly', 'RootOnly'))
        result(observation, 'id04', 'invalid' if errors else 'valid', errors,
               'nonvalidating-syntax' if name == 'Syntax' else 'schema-validity')
        witnesses.append(observation)
    id_error, = controls['RootOnly']['Observation']['Diagnostics']
    root_error, = controls['DefaultOnly']['Observation']['Diagnostics']
    require(id_error['Line'] == 4 and root_error['Line'] == 11 and id_error['Message'] != root_error['Message'],
            'id04: distinct remaining defects at their source lines')
    # Inserting the root declaration shifts only the ID-default diagnostic down one line.
    require(root_error in row['Diagnostics'] and dict(id_error, Line=3) in row['Diagnostics'],
            'id04: original diagnostics must match both isolated causes and positions')
    for witness in witnesses:
        require(witness.get('Rule') == ID04_RULE and witness['Controls'] is None
                and (witness is row or witness.get('CompoundControls') is None),
                'id04: rule and nested controls')
        require(witness['Requests'] == [] and witness.get('DefaultAttribute') is None,
                'id04: no requests or default charges')
    excluded.extend(witnesses)
    require(all(r.get('OmittedControl') is None for r in rows[:19]),
            'Old rows cannot claim omission controls')
    row = rows[19]
    controls = row['Controls']
    target, replacement, pinned = REPAIRS[P60_ID]
    require(set(controls) == {'Repair', 'RepairedSha256', 'Syntax', 'Repaired'}
            and controls['Repair'] == f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member'
            and controls['RepairedSha256'] == pinned == repaired_hashes[P60_ID],
            'P60 exact instance-only repair')
    proof = row['OmittedControl']
    require(set(proof) == {'Sha256', 'Bytes', 'Observation'}
            and proof['Sha256'] == P60_OMITTED[1]
            and type(proof['Bytes']) is int and proof['Bytes'] == P60_OMITTED[0],
            'P60 exact omission pin')
    for witness, value, default in ((row, 'JavaBeans', False),
            (controls['Syntax'], 'JavaBeans', False),
            (controls['Repaired'], 'Introduction', False),
            (proof['Observation'], 'Introduction', True)):
        if witness is not row:
            result(witness, P60_ID, 'valid', classification=(
                'nonvalidating-syntax' if witness is controls['Syntax'] else 'schema-validity'))
            require(witness['Controls'] is None and witness.get('OmittedControl') is None,
                    'P60 no nested controls')
        require(witness.get('Rule') == P60_RULE and witness['Requests'] == []
                and witness.get('CompoundControls') is None, 'P60 rule/requests/controls')
        attribute = witness.get('DefaultAttribute')
        require(attribute == dict(Name='chapter', Value=value, IsDefault=default)
                and type(attribute['IsDefault']) is bool, 'P60 actual default provenance')
        excluded.append(witness)
    for row in rows[20:22]:
        identity = row['Id']
        controls = row['Controls']
        target, replacement, pinned = REPAIRS[identity]
        require(set(controls) == {'Repair', 'RepairedSha256', 'Syntax', 'Repaired'}
                and controls['Repair'] == f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member'
                and controls['RepairedSha256'] == pinned == repaired_hashes[identity],
                'P58 exact repair')
        result(controls['Syntax'], identity, 'valid', classification='nonvalidating-syntax')
        result(controls['Repaired'], identity, 'valid')
        if identity == P58_IDS[1]:
            messages = [d['Message'] for d in row['Diagnostics']]
            require(len(set(messages)) == 2 and all(
                sum(bool(re.search(r"['\"]" + name + r"['\"]", m)) for m in messages) == 1
                for name in ('raw', 'ascii')) and all(
                sum(bool(re.search(r"['\"]" + name + r"['\"]", m)) for name in ('raw', 'ascii')) == 1
                and 'notation' in m.lower() and ('undeclared' in m.lower() or 'not declared' in m.lower())
                for m in messages), 'P58 distinct individually named missing notations')
        for witness in (row, controls['Syntax'], controls['Repaired']):
            require(witness.get('Rule') == P58_RULE and witness['Requests'] == []
                    and witness.get('DefaultAttribute') is None,
                    'P58 rule, requests and default evidence')
            require(witness is row or witness['Controls'] is None, 'P58 recursive controls')
            excluded.append(witness)
    for row, pin, errors in zip(rows[22:], NEW_PINS, NEW_ERRORS):
        identity = pin[0]
        witnesses = [row]
        if identity in REPAIRS:
            controls = row['Controls']
            target, replacement, sha = REPAIRS[identity]
            require(set(controls) == {'Repair', 'RepairedSha256', 'Syntax', 'Repaired'} and
                    controls['Repair'] == f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member' and
                    controls['RepairedSha256'] == sha == repaired_hashes[identity], 'Exact new repair identity')
            result(controls['Syntax'], identity, 'valid', classification='nonvalidating-syntax')
            result(controls['Repaired'], identity, 'valid')
            witnesses.extend((controls['Syntax'], controls['Repaired']))
        else:
            require(row['Controls'] is None, 'Valid original has no derived controls')
        for witness in witnesses:
            require(witness.get('Rule') == NEW_RULES[identity], 'Exact new normative rule attribution')
            require(witness['Requests'] == [] and witness.get('CompoundControls') is None and
                    witness.get('OmittedControl') is None and
                    (witness is row or witness['Controls'] is None), 'New row requests/nested controls')
            attribute = witness.get('DefaultAttribute')
            expected = (dict(Name='bar', Value='declared', IsDefault=False)
                        if identity in ('rmt-e2e-9a', 'rmt-e2e-9b') and
                        witness is not (row['Controls'] or {}).get('Syntax') else None)
            require(attribute == expected and (attribute is None or type(attribute['IsDefault']) is bool),
                    'E9 explicit attribute provenance; no unused-default substitution')
            if identity in NEW_FORMS:
                wire = NEW_FORMS[identity]
                require(type(witness['ThirdForm']['Bytes']) is int and
                    witness['ThirdForm'] == dict(Classification='actual-third-form-utf8',
                    Detail='Bounded finite subset only; not compared to OUTPUT3.',
                    Utf8Base64=base64.b64encode(wire).decode('ascii'), Sha256=digest(wire), Bytes=len(wire)),
                    'Independent original Third Form')
            else:
                excluded.append(witness)
    for row in excluded:
        require(row is rows[19] or row.get('OmittedControl') is None,
                'Unexpected nested or previous omission controls')
        require(row is rows[18] or row.get('CompoundControls') is None,
                'Unexpected nested or previous compound controls')
        require(row['ThirdForm'] == dict(
            Classification='excluded',
            Detail='Finite authenticated valid originals only; no OUTPUT3 comparison or validity effect.',
            Utf8Base64=None, Sha256=None, Bytes=None),
            f"{row['Id']}: invalid/derived Third Form must be excluded")


def validate_paired_report(report, legacy, authentication, repaired_hashes, native_comparison=False):
    require(report['Mode'] == 'finite-pinned-dtd-validation-paired-originals', 'Paired mode')
    require(len(report['Results']) == len(legacy['Results']) == 32, 'Exact paired row count')
    stripped = dict(report, Mode='finite-pinned-dtd-validation', Results=[])
    for original, row in zip(legacy['Results'], report['Results']):
        syntax = row['NonvalidatingOriginal']
        pin, = [p for p in PINS if p[0] == row['Id'] and p[1].endswith('.xml')]
        identity, member, length, sha = pin
        require(set(syntax) == {'Mode', 'Id', 'Expected', 'Input', 'Status', 'Stage',
                'Classification', 'Eof', 'ValidityErrors', 'Diagnostics', 'Requests',
                'DependenciesComplete', 'Detail'}, 'Exact paired syntax shape; no controls')
        require(syntax['Mode'] == 'native-ValidationType.None-original' and
                syntax['Expected'] == original['Expected'] and
                syntax['Input'] == dict(Path=member, Sha256=sha, Length=length) and
                type(syntax['Input']['Length']) is int and
                syntax['DependenciesComplete'] is True and syntax['Requests'] == original['Requests'],
                'Paired original identity and independent dependency receipt')
        result(syntax, identity, original['Expected'], classification='nonvalidating-syntax')
        stripped['Results'].append({k: v for k, v in row.items() if k != 'NonvalidatingOriginal'})
    require(stripped == legacy, 'Legacy validating rows unchanged after removing only opt-in field')
    validate_report(stripped, authentication, repaired_hashes, native_comparison)


def main():
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    for name in ('host', 'dll', 'zip', 'evidence'):
        parser.add_argument('--' + name, required=True, type=Path)
    parser.add_argument('--native-comparison', action='store_true',
                        help='opt in to authenticated native E15g/E15h misses and exact original E9b missing location; comparison only')
    args = parser.parse_args()
    require(sys.flags.isolated, 'Run with python3 -I (isolated mode).')
    for name in ('host', 'dll', 'zip'):
        path = getattr(args, name)
        require(path.is_absolute() and path.is_file(), f'--{name}: absolute existing file required')
    require(args.evidence.is_absolute(), '--evidence must be absolute')
    # Refuse stale evidence before any CLI invocation; never reuse or overwrite it.
    args.evidence.mkdir(parents=False, exist_ok=False)
    evidence = args.evidence
    require(args.zip.stat().st_size == 1574648, 'Pinned archive length mismatch')
    archive = args.zip.read_bytes()
    require(digest(archive) == ARCHIVE_HASH, 'Pinned archive SHA-256 mismatch')
    authentication, repaired_hashes = authenticate(args.zip)

    def run(label, zip_path, report, expected_exit, parse_report=True, paired=False):
        command = [str(args.host), str(args.dll), '--validate-dtd',
                   *(['--paired-originals'] if paired else []), str(zip_path), str(report)]
        receipt = dict(Command=command, TimeoutSeconds=60)
        try:
            with (evidence / (label + '.stdout')).open('xb') as out, \
                    (evidence / (label + '.stderr')).open('xb') as err:
                completed = subprocess.run(command, cwd=evidence, stdin=subprocess.DEVNULL,
                                           stdout=out, stderr=err, timeout=60, check=False)
            receipt['ExitCode'] = completed.returncode
        except subprocess.TimeoutExpired:
            receipt['TimedOut'] = True
            raise
        finally:
            (evidence / (label + '.command.json')).write_text(json.dumps(receipt, indent=2) + '\n')
        if expected_exit is not None:
            require(completed.returncode == expected_exit, f'{label}: exit {completed.returncode}')
        elif completed.returncode not in (0, 1):
            raise RuntimeError(f'{label}: unexpected exit {completed.returncode}')
        require(report.stat().st_size <= 4 * 1024 * 1024, f'{label}: oversized report')
        return json.loads(report.read_bytes()) if parse_report else None

    report_path = evidence / 'validation.json'
    report = run('validation', args.zip, report_path, None if args.native_comparison else 0)
    validate_report(report, authentication, repaired_hashes, args.native_comparison)
    known_misses = [row['Id'] for row in report['Results'] if row['Status'] == 'fail']
    require(all(identity in NATIVE_MISSES for identity in known_misses), 'Unexpected native comparison outcome')
    actual_exit = 1 if known_misses else 0
    require(json.loads((evidence / 'validation.command.json').read_bytes())['ExitCode'] == actual_exit,
            'validation: producer exit does not match native comparison outcome')
    paired = run('paired-originals', args.zip, evidence / 'paired-originals.json',
                 None if args.native_comparison else 0, paired=True)
    validate_paired_report(paired, report, authentication, repaired_hashes, args.native_comparison)
    paired_misses = [row['Id'] for row in paired['Results'] if row['Status'] == 'fail']
    require(paired_misses == known_misses and
            json.loads((evidence / 'paired-originals.command.json').read_bytes())['ExitCode'] == actual_exit,
            'paired-originals: native outcome/producer exit differs')

    # A one-byte archive drift must fail authentication, before any XML validation.
    drift_path = evidence / 'drift.zip'
    drift_path.write_bytes(archive[:-1] + bytes([archive[-1] ^ 1]))
    drift = run('drift', drift_path, evidence / 'drift.json', 1)
    for key, value in dict(Mode='finite-pinned-dtd-validation', Stage='archive-authentication',
                           Failure='Archive SHA-256 mismatch.', FailureClassification='harness',
                           Authenticated=False, Authentication=[], Results=[]).items():
        require(drift[key] == value, f'drift: {key} (no validation permitted)')

    existing = evidence / 'existing-report.json'
    before = b'Existing report sentinel: must not be overwritten.\n'
    existing.write_bytes(before)
    run('existing-report', args.zip, existing, 2, parse_report=False)
    require(existing.read_bytes() == before, 'Existing report was overwritten')
    run('paired-existing-report', args.zip, existing, 2, parse_report=False, paired=True)
    require(existing.read_bytes() == before, 'Paired invocation overwrote existing report')
    refused = evidence / 'refused-report.json'
    for label, options in (
            ('paired-missing-report', ['--paired-originals', str(args.zip)]),
            ('paired-duplicate-option', ['--paired-originals', '--paired-originals', str(args.zip), str(refused)]),
            ('paired-trailing-option', [str(args.zip), str(refused), '--paired-originals'])):
        command = [str(args.host), str(args.dll), '--validate-dtd', *options]
        with (evidence / (label + '.stdout')).open('xb') as out, (evidence / (label + '.stderr')).open('xb') as err:
            completed = subprocess.run(command, cwd=evidence, stdin=subprocess.DEVNULL,
                                       stdout=out, stderr=err, timeout=60, check=False)
        (evidence / (label + '.command.json')).write_text(json.dumps(dict(
            Command=command, TimeoutSeconds=60, ExitCode=completed.returncode), indent=2) + '\n')
        require(completed.returncode == 2 and not refused.exists(), label + ': CLI refusal/no output')
    if args.native_comparison:
        misses = [row['Id'] for row in report['Results'] if row['Status'] == 'fail']
        require(all(identity in NATIVE_MISSES for identity in misses), 'Unexpected native comparison outcome')
        print(('COMPARISON ONLY: native misses ' + ', '.join(misses) if misses else
               'COMPARISON ONLY: native matches all 32 cases') + '; evidence: ' + str(evidence))
    else:
        print('PASS: finite compiled --validate-dtd regression; evidence: ' + str(evidence))


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, RuntimeError,
            subprocess.SubprocessError, zipfile.BadZipFile) as error:
        print('FAIL: ' + str(error), file=sys.stderr)
        sys.exit(1)
