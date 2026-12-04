#!/usr/bin/env python3
"""Offline raw Fourth report check; no execution, extraction or compliance claim.

Usage: python3 verify-fourth-edition.py --archive original.zip \
    --ordinary ordinary.json --capped capped.json
Exit 0: consistent bounded observations; 1: observed mismatch, harness failure or
transport difference; 2: integrity/input failure. No Fifth outcomes are an oracle.
"""
import argparse
from collections import Counter
import importlib.util
import io
import json
from pathlib import Path
import sys
import zipfile

# Fixed trusted sibling, never selected by report data. Only catalog()/byte helpers.
_spec = importlib.util.spec_from_file_location(
    'fourth_original_catalog', Path(__file__).with_name('verify-canonical-corpus.py'))
_original = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_original)
require = _original.require
digest = _original.digest
# Fixed trusted sibling for the current owned/native exception contract only.
_index_spec = importlib.util.spec_from_file_location(
    'fourth_exception_contract', Path(__file__).with_name('rule-index.py'))
_index = importlib.util.module_from_spec(_index_spec)
_index_spec.loader.exec_module(_index)
ROWS = [*(f'XML10-ed{i}' for i in range(1, 6)), 'XML11-ed1', 'XML11-ed2',
        'NS10-ed1', 'NS10-ed2', 'NS10-ed3', 'NS11-ed1', 'NS11-ed2']
TARGETS = {'XML10-ed4': 1604, 'NS10-ed3': 48}
OVERLAY_IDS = [*(f'hst-bh-{i:03d}' for i in range(1, 7)),
               *(f'hst-lhs-{i:03d}' for i in range(7, 10))]
MANIFEST = 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52'
COHORT = '14e0293032c394d0a9da3d8efa8db8c3e5b46b14cab4793f92f8daa2e1cc9d93'
RATIONALE = ('Authenticated 2013 corpus: W3C release notes explain Fifth Edition tagging; '
             'IBM README identifies XML 1.0 and XMLTEST is dated 1998. Exact frozen cohort '
             'attributed only to XML 1.0 editions 1–4; original VERSION remains absent.')
OVERLAY = dict(Correction=dict(
    ManifestSha256=MANIFEST, FromBaseUri='eduni/namespaces/misc/', ToBaseUri='eduni/misc/',
    Reason='The 20130923 root catalog points its misc TESTCASES at eduni/namespaces/misc/, '
           'but the eduni-misc entity and all nine inputs reside in eduni/misc/. '
           'Change only xml:base in memory.'), CaseIds=OVERLAY_IDS)
PROVENANCE = {'xmlconf/xmlconf.xml', 'xmlconf/ibm/ibm_oasis_readme.txt',
              'xmlconf/xmltest/readme.html'}
# Exact ordered Fourth registry projection; not a translation of Fifth rules.
FOURTH_PROFILE_SHA = '1c417145ea53b1e9016c35a601309d7757083c3df29cfd2436fe110cdeb32ace'
def version_links(quote, spacing):
    return (('23', 'XMLDecl', 'Original begins with a complete minimal XML declaration; optional encoding and standalone declarations are absent.'),
            ('24', 'VersionInfo', f'Actual VersionInfo has a separating space, version, Eq and {quote}-quoted 1.0.'),
            ('25', 'Eq', f'Actual equals sign has {spacing}; the raw spelling, not the catalog description, is the evidence.'),
            ('26', 'VersionNum', 'Actual quoted version is the Fourth Edition literal 1.0; finite positive context, not general version admission.'))


# Finite independent review of the pinned IBM valid catalog and original members
# against the dated Fourth Recommendation. SECTIONS remains historical metadata.
FOURTH_LINKS = (
    ('ibm-valid-P01-ibm01v01.xml', 'valid/P01/ibm01v01.xml', '2.1',
     'valid/P01/out/ibm01v01.xml', '7536063c2b83f1734324f4f864c1cfbd5881d1320be1c8cb74d0556a09109e7d',
     (('1', 'document', 'Declaration, comments, internal DOCTYPE and PI precede one animal root; trailing comment and whitespace are Misc.'),
      ('39', 'element', 'Actual animal, tiger and leopard use STag content ETag; cat, small and big use EmptyElemTag. Both alternatives occur.'),
      ('40', 'STag', 'Actual animal and leopard start-tags have no attributes; tiger has an S-separated color attribute.'),
      ('41', 'Attribute', 'Actual color="white" supplies Name Eq AttValue in a start-tag, not merely an ATTLIST declaration.'),
      ('42', 'ETag', 'Actual tiger, leopard and animal end-tags contain the Name without optional trailing S.'),
      ('43', 'content', 'Actual animal and leopard contain nested elements and intervening whitespace CharData; tiger contains literal text. Other content alternatives are not claimed.'),
      ('44', 'EmptyElemTag', 'Actual cat, small and big empty-element tags have zero attributes and no optional trailing S.'),
      ('14', 'CharData', 'Actual tiger literal text contains neither markup open, entity-reference open nor CDATA terminator; interelement whitespace also occurs.'),
      ('15', 'Comment', 'Actual complete prolog and trailing comments have bodies without a double hyphen.'),
      ('16', 'PI', 'Actual prolog music PI includes a target, separating space, ordinary quoted PI data and closing delimiter.'),
      ('17', 'PITarget', 'Actual music target is a Fourth Edition Name and not a case variant of xml.'),
      ('22', 'prolog', 'Actual XML declaration, whitespace and comment precede the internal DOCTYPE; comment, PI and whitespace precede the animal element.'),
      ('27', 'Misc', 'Actual prolog contains Comment, PI and S alternatives.'),
      ('28', 'doctypedecl', 'Actual animal DOCTYPE includes an internal subset and no ExternalID.'),
      ('28a', 'DeclSep', 'Actual whitespace between internal declarations witnesses the S alternative, not PEReference.'),
      ('28b', 'intSubset', 'Actual ELEMENT and ATTLIST declarations are interspersed with S inside the subset.'),
      ('29', 'markupdecl', 'Actual ELEMENT and ATTLIST declarations witness elementdecl and AttlistDecl alternatives.'),
      ('32', 'SDDecl', 'Actual double-quoted standalone=yes follows the encoding declaration, a positive syntax witness only.'),
      ('45', 'elementdecl', 'Actual complete ELEMENT declarations contain the opener, required separators, Name, contentspec and closing delimiter.'),
      ('46', 'contentspec', 'Actual declarations supply EMPTY, ANY, Mixed and children alternatives.'),
      ('47', 'children', 'Actual animal declaration uses a parenthesized choice followed by +.'),
      ('48', 'cp', 'Actual cat, tiger and leopard are unsuffixed Name particles.'),
      ('49', 'choice', 'Actual three particles are pipe-separated; the outer + belongs to children, not a branch.'),
      ('51', 'Mixed', 'Actual tiger declaration uses the unstarred text-only (#PCDATA) alternative.'),
      ('52', 'AttlistDecl', 'Actual internal tiger ATTLIST declaration has one attribute definition.'),
      ('53', 'AttDef', 'Actual color definition includes separators before Name, AttType and DefaultDecl.'),
      ('54', 'AttType', 'Actual color declaration uses the StringType branch.'),
      ('55', 'StringType', 'Actual attribute type is the CDATA literal.'),
      ('60', 'DefaultDecl', 'Actual declaration uses #REQUIRED; the tiger has a color attribute, without a validity claim.'),
      ('10', 'AttValue', 'Actual tiger start-tag has double-quoted color="white" with ordinary characters, not references.'),
      ('5', 'Name', 'Actual animal element name and music PI target consist of ASCII letters under the Fourth Edition Name production.'),
      ('84', 'Letter', 'Actual ASCII letters in animal and music satisfy the BaseChar alternative of Fourth Letter.'),
      ('85', 'BaseChar', 'Actual lowercase ASCII letters in animal and music belong to the Fourth Appendix B a-z BaseChar interval.'),
      ('80', 'EncodingDecl', 'Actual declaration has separating S, encoding keyword, Eq and double-quoted utf-8.'),
      ('81', 'EncName', 'Actual utf-8 starts with an ASCII letter followed by letters, hyphen and digit; finite spelling, not encoding-family completeness.'))),
    ('ibm-valid-P02-ibm02v01.xml', 'valid/P02/ibm02v01.xml', '2.2',
     None, '5baa979a00fc368794a8fa26e7003990dabacad90030ccdea575863f3fa72e9a',
     (('2', 'Char', 'PI data contains legal supplementary scalars and BMP boundary samples; the tab terminates the target. Finite character samples, not name or exhaustive Char evidence.'),
      ('16', 'PI', 'Actual internal-subset PI starts with NAME_09- then a separating tab; data includes legal BMP and supplementary samples and physical CRLF, without an embedded closing delimiter.'),
      ('17', 'PITarget', 'Actual target NAME_09- ends at the tab; later sample labels are PI data. The target is a Fourth Edition Name and not reserved xml.'),
      ('22', 'prolog', 'Actual XML declaration, whitespace, internal DOCTYPE and whitespace precede the book element.'),
      ('27', 'Misc', 'Actual prolog whitespace witnesses S; subset Comment and PI are not Misc here.'),
      ('28', 'doctypedecl', 'Actual book DOCTYPE includes an internal subset and no ExternalID.'),
      ('28a', 'DeclSep', 'Actual whitespace between internal markup declarations witnesses S, not PEReference.'),
      ('28b', 'intSubset', 'Actual ELEMENT declaration, Comment and PI are interspersed with S inside the subset.'),
      ('29', 'markupdecl', 'Actual ELEMENT declaration, Comment and PI witness three markupdecl alternatives.'),
      ('4', 'NameChar', 'Actual NAME_09- target ends at the tab and includes letters, underscore, digits and hyphen; later samples are PI data.'),
      ('88', 'Digit', 'Actual target digits 0 and 9 belong to the Fourth Appendix B U+0030–U+0039 Digit interval.'),
      ('80', 'EncodingDecl', 'Actual declaration has separating S, encoding keyword, Eq and double-quoted UTF-8.'),
      ('81', 'EncName', 'Actual UTF-8 starts with an ASCII letter followed by letters, hyphen and digit; finite uppercase spelling.'))),
    ('ibm-valid-P03-ibm03v01.xml', 'valid/P03/ibm03v01.xml', '2.3',
     None, '8bb41248ddfa811853c01117d84c53425c1cc587844dd7b474b8872603b9a05b',
     (('3', 'S', 'Actual ASCII separators occur in the declaration, DOCTYPE, ELEMENT declaration and after the PI target; no claim that CR survives normalization or all PI data is S.'),)),
    ('ibm-valid-P18-ibm18v01.xml', 'valid/P18/ibm18v01.xml', '2.7',
     'valid/P18/out/ibm18v01.xml', 'fc5ddfa1fc80109253c8d142bb8e3b6b9fd3ab8e6084d36b58c49e4e3d39ae41',
     (('18', 'CDSect', 'Actual element content contains a complete CDATA section composing CDStart, CData and CDEnd.'),
      ('19', 'CDStart', 'Actual opening delimiter is <![CDATA[.'),
      ('20', 'CData', 'Actual body is This is <normal> text; angle brackets are literal text, not a child element, and no CDATA terminator occurs inside the body.'),
      ('21', 'CDEnd', 'Actual closing delimiter is ]]> followed by a space and the student end-tag.'),
      ('22', 'prolog', 'Actual XML declaration, whitespace, internal DOCTYPE, comment and whitespace precede the student element.'),
      ('27', 'Misc', 'Actual prolog contains Comment and S alternatives.'),
      ('28', 'doctypedecl', 'Actual student DOCTYPE includes an internal subset and no ExternalID.'),
      ('28a', 'DeclSep', 'Actual whitespace surrounding the ELEMENT declaration witnesses S, not PEReference.'),
      ('28b', 'intSubset', 'Actual one ELEMENT declaration and surrounding S occur inside the subset.'),
      ('29', 'markupdecl', 'Actual ELEMENT declaration witnesses elementdecl only.'))),
    ('ibm-valid-P24-ibm24v01.xml', 'valid/P24/ibm24v01.xml', '2.8',
     'valid/P24/out/ibm24v01.xml', 'f581fdc268846625b3ed26e91823985732168be9b58205873a01838943e0220e',
     version_links('single', 'no whitespace before or after')),
    ('ibm-valid-P24-ibm24v02.xml', 'valid/P24/ibm24v02.xml', '2.8',
     'valid/P24/out/ibm24v02.xml', '26be0a63c83865dc2c1883afec986cb61a063bf6206a84750dafcbc0acd61e84',
     version_links('double', 'no whitespace before or after')),
    ('ibm-valid-P25-ibm25v02.xml', 'valid/P25/ibm25v02.xml', '2.8',
     'valid/P25/out/ibm25v02.xml', '5da5c94975f8e71c4fcff74d421d07fca9d792ef05a4c34aeef537096c63ee19',
     version_links('single', 'one ASCII space before and none after')),
    ('ibm-valid-P25-ibm25v03.xml', 'valid/P25/ibm25v03.xml', '2.8',
     'valid/P25/out/ibm25v03.xml', 'e70a75af8a6bde16662465a3f8d19bb23c5d95ff2fc27d377e7d64d5b3bef714',
     version_links('single', 'no whitespace before and one ASCII space after')),
    ('ibm-valid-P25-ibm25v04.xml', 'valid/P25/ibm25v04.xml', '2.8',
     'valid/P25/out/ibm25v04.xml', 'f9b3e753750a3720f13223646ccfd04d62c747bbe6273f9a61fd0d1621987ce8',
     version_links('single', 'one ASCII space before and after')),
    ('ibm-valid-P56-ibm56v07.xml', 'valid/P56/ibm56v07.xml', '3.3.1',
     'valid/P56/out/ibm56v07.xml', '754afd187ff58e17d8c665752a6ead5399352b0f8c283b737cac453b939e17db',
     (('6', 'Names', 'Actual IDREFS attribute reference contains AC456 Q123, two Names separated by one space. Lexical relevance only, not IDREF resolution or validity.'),)),
    ('ibm-valid-P66-ibm66v01.xml', 'valid/P66/ibm66v01.xml', '4.1',
     'valid/P66/out/ibm66v01.xml', '4f19a350e46f0faa31fe52a2fa1f63bf240fa015352e98306a39d1c7f085dd99',
     (('66', 'CharRef', 'Actual content has four decimal and twenty hexadecimal character references, witnessing both lexical alternatives with finite representative values.'),
      ('67', 'Reference', 'Actual character references supply the CharRef alternative of Reference.'))),
    ('ibm-valid-P86-ibm86v01.xml', 'valid/P86/ibm86v01.xml', 'B.',
     None, 'a6161fd791ec42e4e40e7256addaea134167f4fe3dc7e95817a9123dacd08de0',
     (('86', 'Ideographic', 'Actual PI target contains U+4E00, U+9FA5, U+76D2, U+3007, U+3021, U+3029 and U+3025, all in the dated Fourth Ideographic table.'),)),
    ('ibm-valid-P87-ibm87v01.xml', 'valid/P87/ibm87v01.xml', 'B.',
     None, '8bfae28f6ebeeefcb6587067e321b0a8c38d68a225a8f463c7d9209e1cf5a17e',
     (('87', 'CombiningChar', 'Actual PI target contains 210 distinct non-ASCII scalars in the dated Fourth CombiningChar table, including U+0300, U+0345 and U+0322.'),)),
    ('ibm-valid-P89-ibm89v01.xml', 'valid/P89/ibm89v01.xml', 'B.',
     None, 'b074dc6a46d2445ce31f6bfdc50b810758cdf2780a105d0fe76afb9f98045ee7',
     (('89', 'Extender', 'Actual PI target contains 16 distinct non-ASCII scalars in the dated Fourth Extender table, including U+00B7, U+02D0, U+02D1, U+0387 and U+0640.'),)))

# Explicit non-IBM catalog/member/attribute pins in original catalog order.
# Historical SECTIONS brackets on the OASIS original do not authenticate a citation edition.
FOURTH_OTHER_LINKS = (
    ('xmlconf/xmltest/xmltest.xml', 'xmlconf/xmltest/valid/sa/053.xml',
     dict(TYPE='valid', ENTITIES='none', ID='valid-sa-053', URI='valid/sa/053.xml',
          SECTIONS='4.4.2', OUTPUT='valid/sa/out/053.xml', RECOMMENDATION='XML1.0', NAMESPACE='yes'),
     'cb72801034f2a474a26b5626f9d838fd8af941e1638f4eff7e80cf80fef2ad0a',
     (('45', 'elementdecl', 'Actual two complete ELEMENT declarations contain the required separators, names and contentspecs.'),
      ('46', 'contentspec', 'Actual (e) supplies children and EMPTY supplies the keyword alternative.'),
      ('47', 'children', 'Actual (e) is a sequence without an occurrence suffix.'),
      ('48', 'cp', 'Actual e is an unsuffixed Name particle.'),
      ('50', 'seq', 'Actual (e) is a singleton sequence; zero comma continuations are allowed. The internal entity is incidental, not an expansion-correctness claim.'),
      ('9', 'EntityValue', 'Actual internal general declaration has a double-quoted literal with ordinary markup characters.'),
      ('67', 'Reference', 'Actual instance general entity reference supplies the EntityRef alternative.'),
      ('68', 'EntityRef', 'Actual instance reference has the ampersand, Name and semicolon spelling; syntax only.'),
      ('70', 'EntityDecl', 'Actual declaration supplies the GEDecl alternative.'),
      ('71', 'GEDecl', 'Actual one internal general declaration has the required separators, Name and EntityDef.'),
      ('73', 'EntityDef', 'Actual declaration supplies the EntityValue alternative, not ExternalID; no replacement-correctness claim.'))),
    ('xmlconf/xmltest/xmltest.xml', 'xmlconf/xmltest/valid/sa/058.xml',
     dict(TYPE='valid', ENTITIES='none', ID='valid-sa-058', URI='valid/sa/058.xml',
          SECTIONS='3.3.3', OUTPUT='valid/sa/out/058.xml', RECOMMENDATION='XML1.0', NAMESPACE='yes'),
     '39bbe31e5a853122a02f4913b87e636c92b26427b953d195b4311def1f615cfe',
     (('7', 'Nmtoken', 'Actual NMTOKENS attribute contains digit tokens. Contract-derived normalized lexical value is 1 2, with each token satisfying Nmtoken; no delivered normalization or standalone NMTOKEN attribute claim.'),
      ('8', 'Nmtokens', 'Contract-derived normalized lexical value 1 2 supplies two space-separated Nmtokens, not an observed delivered value.'))),
    ('xmlconf/oasis/oasis.xml', 'xmlconf/oasis/p46pass1.xml',
     dict(TYPE='valid', SECTIONS='3.2 3.2.1 3.2.2 [45] [46] [47] [51]', ID='o-p46pass1',
          URI='p46pass1.xml', ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes'),
     '9be953fe0fe228d29044ff14dfa1073bdc99b7f32f023cbf2c7a813fc41241ca',
     (('45', 'elementdecl', 'Actual four complete ELEMENT declarations contain the required syntax.'),
      ('46', 'contentspec', 'Actual declarations supply ANY, EMPTY, Mixed and children alternatives.'),
      ('47', 'children', 'Actual (a,b) supplies children without an occurrence suffix.'),
      ('48', 'cp', 'Actual a and b are unsuffixed Name particles.'),
      ('50', 'seq', 'Actual (a,b) supplies a comma continuation.'),
      ('51', 'Mixed', 'Actual (#PCDATA)* uses the first alternative with zero named repetitions. Root instance is only empty doc; a/b/c are declaration-syntax witnesses, not exercised instance models.'))),
    ('xmlconf/oasis/oasis.xml', 'xmlconf/oasis/p56pass1.xml',
     dict(TYPE='valid', SECTIONS='3.3.1 [56]', ID='o-p56pass1', URI='p56pass1.xml',
          ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes'),
     '2ea9e60b0a546b4d071c95831bfc370922db86fc975993affbc8842807cd604c',
     (('52', 'AttlistDecl', 'Actual seven complete internal ATTLIST declarations.'),
      ('53', 'AttDef', 'Actual attribute definitions contain the required separators.'),
      ('54', 'AttType', 'Actual attribute declarations use the TokenizedType branch.'),
      ('56', 'TokenizedType', 'Actual declarations use ID, IDREF, IDREFS, ENTITY, ENTITIES, NMTOKEN and NMTOKENS. Instance is only empty doc; no token-value or entity-use observation is claimed.'),
      ('60', 'DefaultDecl', 'Actual #IMPLIED follows each tokenized type.'))),
    ('xmlconf/oasis/oasis.xml', 'xmlconf/oasis/p57pass1.xml',
     dict(TYPE='valid', SECTIONS='3.3.1 [57]', ID='o-p57pass1', URI='p57pass1.xml',
          ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes'),
     'e4f8ba96bf577bfa9864c5b9a4b9fd4661ab8fc8510603c8b376699104547203',
     (('52', 'AttlistDecl', 'Actual two complete internal ATTLIST declarations.'),
      ('53', 'AttDef', 'Actual attribute definitions contain the required separators.'),
      ('54', 'AttType', 'Actual attribute declarations use the EnumeratedType branch.'),
      ('57', 'EnumeratedType', 'Actual (a|b) and NOTATION (a|b) witness both branches.'),
      ('58', 'NotationType', 'Actual NOTATION (a|b) has two Name alternatives; the names are internally declared with inert system identifiers. No resource access or validity claim.'),
      ('59', 'Enumeration', 'Actual (a|b) supplies two Nmtoken spellings and a pipe continuation.'),
      ('60', 'DefaultDecl', 'Actual #IMPLIED follows both enumerated declarations.'),
      ('11', 'SystemLiteral', 'Actual internal notation system identifiers a and b are double-quoted inert literals.'),
      ('75', 'ExternalID', 'Actual notation declarations use the SYSTEM alternative of ExternalID; syntax only, not resource retrieval.'),
      ('82', 'NotationDecl', 'Actual a and b have complete internal SYSTEM notation declarations.'))),
    ('xmlconf/oasis/oasis.xml', 'xmlconf/oasis/p60pass1.xml',
     dict(TYPE='valid', SECTIONS='3.3.2 [60]', ID='o-p60pass1', URI='p60pass1.xml',
          ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes'),
     '26067e90012a0cea6b5c84fdeda1bb3617b37c14652e61a4d1b28ae3dee055e2',
     (('52', 'AttlistDecl', 'Actual four complete internal ATTLIST declarations.'),
      ('53', 'AttDef', 'Actual attribute definitions contain the required separators.'),
      ('54', 'AttType', 'Actual attribute declarations use the StringType branch.'),
      ('55', 'StringType', 'Actual declarations use the CDATA literal.'),
      ('60', 'DefaultDecl', 'Actual #REQUIRED, #IMPLIED, #FIXED with double-quoted value, and bare single-quoted default occur. No default insertion or fixed-value enforcement observation is claimed.'),
      ('10', 'AttValue', 'Actual double-quoted fixed and single-quoted ordinary defaults, plus a double-quoted instance attribute, witness both quote alternatives with ordinary characters. No default insertion claim.'))),
    ('xmlconf/oasis/oasis.xml', 'xmlconf/oasis/p76pass1.xml',
     dict(TYPE='valid', SECTIONS='4.2.2 [76]', ID='o-p76pass1', URI='p76pass1.xml',
          ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes'),
     '9e383d60b668f899d7cf6a6d05e0bb2e6e9c072bfcc8db1547c2a04ce027e7dc',
     (('11', 'SystemLiteral', 'Actual two unparsed declarations contain double-quoted system identifiers, treated as inert literals.'),
      ('12', 'PubidLiteral', 'Actual notation contains the double-quoted public identifier Unknown.'),
      ('13', 'PubidChar', 'Actual Unknown supplies ASCII letter samples from PubidChar, not its complete alphabet.'),
      ('75', 'ExternalID', 'Actual unparsed declarations use the SYSTEM alternative. The PUBLIC notation without system literal is PublicID, not the PUBLIC ExternalID alternative.'),
      ('76', 'NDataDecl', 'Actual NDATA and notation Name occur in inline and multiline whitespace layouts; the root is empty doc and neither entity is referenced.'),
      ('82', 'NotationDecl', 'Actual internal PUBLIC notation uses PublicID without a system literal.'),
      ('83', 'PublicID', 'Actual PUBLIC Unknown notation has no following system literal; inert identifier syntax only.'))))


def fourth_pins():
    for catalog, member, attrs, sha, links in FOURTH_OTHER_LINKS:
        yield catalog, member, dict(attrs), sha, links
    for identity, uri, section, output, sha, links in FOURTH_LINKS:
        attrs = dict(URI=uri, TYPE='valid', ID=identity, ENTITIES='none', SECTIONS=section,
                     RECOMMENDATION='XML1.0', NAMESPACE='yes')
        if output is not None:
            attrs['OUTPUT'] = output
        yield 'xmlconf/ibm/ibm_oasis_valid.xml', 'xmlconf/ibm/' + uri, attrs, sha, links


def exact(actual, expected, label):
    require(json.dumps(actual, sort_keys=True) == json.dumps(expected, sort_keys=True), label)


def load(path, *, with_hash=False):
    def pairs(items):
        result = {}
        for key, value in items:
            require(key not in result, 'duplicate JSON key: ' + key)
            result[key] = value
        return result
    raw = _original.read(path)
    report = json.loads(raw, object_pairs_hook=pairs,
                        parse_constant=lambda value: require(False, 'nonfinite JSON number'))
    return (report, digest(raw)) if with_hash else report


def classification(profile, attrs):
    """Independent metadata-only applicability; not a parser outcome oracle."""
    namespace = profile.startswith('NS')
    recommendation = attrs.get('RECOMMENDATION', 'XML1.0')
    versions = attrs.get('VERSION', '').split()
    editions = attrs.get('EDITION', '').split()
    if namespace != recommendation.startswith('NS'):
        return 'not-applicable'
    if namespace:
        shared = (recommendation == 'NS1.0-errata1e' and
                  attrs['ID'] in ('rmt-ns-e1.0-13a', 'rmt-ns-e1.0-13b', 'rmt-ns-e1.0-13c') and
                  attrs.get('SECTIONS') == 'NE13' and attrs['TYPE'] == 'not-wf' and
                  attrs['URI'] == 'NE13' + attrs['ID'][-1] + '.xml' and
                  'VERSION' not in attrs and 'EDITION' not in attrs)
        if not shared and (recommendation == 'NS1.1') != profile.startswith('NS11'):
            return 'not-applicable'
    else:
        if editions and len(versions) != 1:
            return 'unresolved'
        version = '1.0' if profile.startswith('XML10') else '1.1'
        if versions and version not in versions:
            return 'not-applicable'
        if editions and profile[-1] not in editions:
            return 'not-applicable'
    if namespace and editions and len(versions) != 1:
        return 'unresolved'
    if attrs.get('NAMESPACE', 'yes') == 'no' or attrs.get('ENTITIES', 'none') != 'none':
        return 'policy-excluded'
    return 'optional' if attrs['TYPE'] == 'error' else 'applicable'


def cohort_member(attrs):
    return 'VERSION' not in attrs and attrs.get('EDITION') == '1 2 3 4'


def verify_explicit_provenance(inventory):
    # Recommendation is provenance, not the selected XML version. The three
    # XML1.1-provenance originals explicitly select XML 1.0 editions 1–4.
    ids = sorted(r['Id'] for r in inventory if
                 r['Attributes'].get('RECOMMENDATION') == 'XML1.1' and
                 r['Attributes'].get('VERSION') == '1.0' and
                 r['Attributes'].get('EDITION') == '1 2 3 4')
    exact(ids, ['rmt-014', 'rmt-016', 'rmt-019'], 'explicit VERSION 1.0 provenance rows')


def selectable(attrs):
    versions = attrs.get('VERSION', '').split()
    editions = attrs.get('EDITION', '').split()
    recommendation = attrs.get('RECOMMENDATION', '')
    return not (recommendation.startswith('NS1.1') or
                (versions and '1.0' not in versions) or
                (not versions and recommendation == 'XML1.1') or
                (editions and '4' not in editions) or
                (editions and len(versions) != 1 and not cohort_member(attrs)) or
                attrs.get('NAMESPACE') == 'no' or attrs.get('ENTITIES', 'none') != 'none' or
                attrs['TYPE'] not in ('valid', 'invalid', 'not-wf'))


def input_member(original):
    member = original['InputMember']
    if original['Id'] in OVERLAY_IDS:
        require(member.startswith('xmlconf/eduni/namespaces/misc/'), 'overlay original mapping')
        member = member.replace('xmlconf/eduni/namespaces/misc/', 'xmlconf/eduni/misc/', 1)
    return member


def bind_input(case, original, names, identities):
    member = input_member(original)
    require(member in names and member in identities and
            case['InputSha256'] == identities[member]['Sha256'],
            'executed input not bound to original catalog member')


def validate_outcome(case, xml_exception_type=None):
    status, evidence = case['Status'], case['ProductionEvaluation']
    attempted = case['InputSha256'] is not None
    execution = ('not-run' if not attempted else
                 {'pass': 'pass', 'fail': 'mismatch', 'policy-excluded': 'policy-excluded'}.get(status, 'indeterminate'))
    exact(case['ExecutionStatus'], execution, 'execution status')
    if not attempted:
        require(evidence is None and status not in ('pass', 'fail'), 'nonexecution credited')
        return
    if status == 'harness-error':
        require(evidence is None, 'harness error evidence')
        return
    require(isinstance(evidence, dict) and set(evidence) ==
            {'Outcome', 'ExceptionType', 'LineNumber', 'LinePosition', 'SourceUri'}, 'outcome schema')
    outcome = evidence['Outcome']
    require(outcome in ('accepted-to-eof', 'rejected', 'policy-excluded', 'incomplete'), 'unknown outcome')
    if outcome in ('accepted-to-eof', 'incomplete'):
        require(all(evidence[k] is None for k in ('ExceptionType', 'LineNumber', 'LinePosition', 'SourceUri')),
                'EOF/incomplete exception evidence')
    else:
        require(isinstance(evidence['ExceptionType'], str) and bool(evidence['ExceptionType']), 'exception type')
        if xml_exception_type is not None:
            _index.validate_processing_exception(evidence, xml_exception_type)
        for key in ('LineNumber', 'LinePosition'):
            value = evidence[key]
            require(value is None or (type(value) is int and 0 <= value <= 2147483647), 'coordinate')
        require((evidence['LineNumber'] is None) == (evidence['LinePosition'] is None), 'partial location')
        require(evidence['SourceUri'] is None or isinstance(evidence['SourceUri'], str), 'source URI')
    expected = {'policy-excluded': 'policy-excluded', 'incomplete': 'unverified'}.get(outcome)
    if expected is None:
        expected = 'pass' if ((outcome == 'accepted-to-eof') ==
                              (case['Attributes']['TYPE'] in ('valid', 'invalid'))) else 'fail'
    exact(status, expected, 'status versus actual outcome/original TYPE')


def verify_policy(report, capped):
    current = _index.routing.matrix(report, 'owned')
    require(report['Mode'] == 'edition-matrix' and report['Engine'] == 'production', 'report mode')
    require(report['ProductionFourthEdition'] is True and report['ProductionStructuredOutcomes'] is True,
            'explicit Fourth structured mode required')
    exact(report['Transport'], 'Public candidate original-byte ' +
          ('nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16' if capped else
           'Stream; strict UTF8/UTF16'), 'transport mode')
    exact(report['ProcessingAxes'], dict(Xml='XML10-ed4', Namespaces='NS10-ed3',
          PairingAuthority='harness-choice-not-w3c-required', NamespaceProcessing='aware',
          NamespaceDisabled='not-implemented', Validation='nonvalidating', Validating='not-implemented',
          Dtd='bounded-internal-public-candidate', ExternalResolution='denied',
          Source='retained-local-snapshot-bytes', Transport='public-candidate-original-byte-' +
          ('nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16' if capped else
           'stream-strict-utf8-utf16'), SourceByteLimit=4 * 1024**2,
          DocumentCharacterLimit=16 * 1024**2, OutputCharacterLimit=None, ElementDepthLimit=1024,
          EntityCharacterLimit=1024**2, EntityDepthLimit=64, ContentModelDepthLimit=64,
          CompleteProfile=False), 'processing axes')
    exact(report['ProductionPolicy'], dict(Reader='XmlSerializerOptions.CreateReader(Stream)',
          **_index.routing.policy(current), AllowDtd=True,
          Parser='Core candidate behind public production facade; not System.Xml byte parser',
          Encoding='strict-utf8-utf16-bom-and-declaration', Dtd='bounded-internal-only',
          ExternalResolution='denied', UnresolvedValues='denied', EntityDepthLimit=64,
          ContentModelDepthLimit=64, BufferSize=4096, CompleteProfile=False,
          XmlEdition='Fourth', ProcessingCombination='XML10-ed4/NS10-ed3',
          Scope='Public complete-value original-byte route; unresolved values including E13 remain policy-excluded'),
          'production policy')
    for key, value in dict(CaseCharacters=16 * 1024**2, ExecutionLimit=10000,
                           WorkLimit=10000 * 16 * 1024**2, FileLimit=4 * 1024**2,
                           TotalLimit=64 * 1024**2, AttributeLimit=1024**2,
                           ReportLimit=64 * 1024**2).items():
        exact(report[key], value, 'resource bound: ' + key)
    for key in ('ProductionEventPolicy', 'ProductionDecodedPolicy', 'DecodedPolicy',
                'OptionalEncodingProbe', 'InternalDtdValidityProbe'):
        require(report.get(key) is None, 'unsupported observer/probe: ' + key)


def verify(report, capped, inventory, identities, catalog_members):
    verify_policy(report, capped)
    identity = report['EngineIdentity']
    current = _index.routing.matrix(report, 'owned')
    xml_exception_type = _index.processing_exception_type(identity, True, current)
    # Unmarked archived reports keep their original schema-only exception checks.
    current_exceptions = 'OwnedExceptionType' in identity
    exact(report['AppliedOverlay'], OVERLAY, 'canonical overlay exact nine')
    exact(report['HistoricalEditionAdjudication'], dict(CohortSha256=COHORT, Cases=309,
          Rationale=RATIONALE, Scope='Applicability only; no historical execution mode or new passes'),
          'authenticated historical applicability')
    exact(report['BehaviorSelection'], 'all-applicable', 'full behavior selection')
    exact(report['SelectedCases'], [], 'no filtered selection')
    exact(report['ManifestSha256'], MANIFEST, 'manifest pin')
    for key, value in dict(ExpectedCases=2585, ActualCases=2585, CountMatches=True).items():
        exact(report['Baseline'][key], value, 'baseline count')
    provenance = report['Provenance']
    require(provenance['ArchiveSha256'] == _original.ARCHIVE and
            provenance['MatchesPinnedArchive'] is True and provenance['SelectedSnapshotVerified'] is True,
            'archive provenance')
    snapshot = provenance['SelectedSnapshot']
    require(snapshot['Verified'] is True and snapshot['OverlayControlExcluded'] is True and
            snapshot['ArchiveMemberPrefix'] == 'xmlconf/', 'snapshot binding')
    members = snapshot['Members']
    names = [m['Member'] for m in members]
    required_members = PROVENANCE | set(catalog_members)
    require(len(names) == len(set(names)) and required_members <= set(names), 'snapshot members/provenance/catalog entities')
    exact(snapshot['ArchiveMembers'], 3697, 'snapshot archive count')
    for member in members:
        name = member['Member']
        require(name in identities, 'unknown snapshot member: ' + name)
        exact(dict(Bytes=member['Bytes'], Sha256=member['Sha256']), identities[name], 'snapshot identity: ' + name)
    exact(snapshot['Files'], len(members), 'snapshot file count')
    exact(snapshot['Bytes'], sum(m['Bytes'] for m in members), 'snapshot byte count')
    exact([r['Profile']['Id'] for r in report['Rows']], ROWS, 'ordered twelve rows')
    observations, unique = [], set()
    counts = Counter()
    for row in report['Rows']:
        profile = row['Profile']['Id']
        exact(row['Total'], 2585, 'row total')
        require(len(row['Results']) == len(inventory) == 2585, 'row inventory length')
        applicable = 0
        for ordinal, (case, original) in enumerate(zip(row['Results'], inventory), 1):
            attrs = original['Attributes']
            exact((case['Ordinal'], case['Id'], case['Attributes']),
                  (ordinal, original['Id'], attrs), 'ordered original metadata')
            coverage = classification(profile, dict(attrs, VERSION='1.0') if cohort_member(attrs) else attrs)
            exact(case['CoverageStatus'], coverage, 'independent applicability')
            if cohort_member(attrs):
                exact(case['OriginalCoverageStatus'], classification(profile, attrs), 'original applicability')
                require(isinstance(case['OriginalCoverageReason'], str) and
                        case['CoverageReason'].startswith(RATIONALE), 'original attribution provenance')
            else:
                require(case['OriginalCoverageStatus'] is None and case['OriginalCoverageReason'] is None,
                        'unexpected attribution')
            applicable += coverage == 'applicable'
            attempted = case['InputSha256'] is not None
            require(case['Status'] in {'pass', 'fail', 'policy-excluded', 'unverified', 'harness-error',
                    'not-evaluated', 'not-applicable', 'optional', 'unresolved'}, 'unknown status')
            if coverage != 'applicable':
                require(not attempted and case['Status'] in (coverage, 'harness-error'), 'excluded execution/status')
            elif profile not in TARGETS or not selectable(attrs):
                require(not attempted and case['Status'] in ('not-evaluated', 'harness-error'), 'inventory/policy execution')
            else:
                # Every applicable target must be attempted, unless a recorded harness failure prevented it.
                require(attempted or case['Status'] == 'harness-error', 'missing target execution')
            if attempted:
                bind_input(case, original, names, identities)
                required_members.add(input_member(original))
                unique.add(ordinal)
            validate_outcome(case, xml_exception_type if current_exceptions else None)
            counts[case['Status']] += 1
            observations.append(case)
        exact(row['Counts'], dict(Counter(c['Status'] for c in row['Results'])), 'row status counts')
        if profile in TARGETS:
            exact(applicable, TARGETS[profile], 'target coverage')
    exact(set(names) == required_members, True, 'exact consumed snapshot members')
    exact(report['Executions'], len(unique), 'physical execution count')
    exact(report['ReservedWork'], len(unique) * 16 * 1024**2, 'reserved work')
    return observations, dict(counts)


def compare(ordinary, capped):
    fields = ('Ordinal', 'Id', 'Attributes', 'InputSha256', 'Status', 'ExecutionStatus',
              'CoverageStatus', 'CoverageReason', 'OriginalCoverageStatus', 'OriginalCoverageReason',
              'ProductionEvaluation', 'Reason')
    require(len(ordinary) == len(capped), 'transport observation count')
    return sum(any(a[k] != b[k] for k in fields) for a, b in zip(ordinary, capped))


def fourth_rule_index(ordinary, capped, registry, inventory, identities, inputs):
    """Only called after full pinned archive/report verification and agreement."""
    profiles = [p for p in registry['Profiles'] if p['Id'] == 'XML10-ed4']
    require(len(profiles) == 1 and digest(_index.encode(profiles[0])) == FOURTH_PROFILE_SHA,
            'Fourth registry projection')
    profile = profiles[0]
    rules = [dict(rule, CuratedFixtureIds=[]) for rule in profile['Rules']]
    bykey = {(r['Kind'], r['Key']): r for r in rules}
    rows = [[r for r in report['Rows'] if r['Profile']['Id'] == 'XML10-ed4'][0]['Results']
            for report in (ordinary, capped)]
    cases = []
    for catalog, member, attrs, sha, links in fourth_pins():
        identity = attrs['ID']
        original, = [r for r in inventory if r['Id'] == identity]
        exact(original['Attributes'], attrs, 'Fourth curated attributes')
        exact(input_member(original), member, 'Fourth curated member')
        require(identities[member]['Sha256'] == sha, 'Fourth curated archive hash')
        observations = []
        for row in rows:
            observed, = [c for c in row if c['Id'] == identity]
            exact(observed['Attributes'], attrs, 'Fourth curated observation attributes')
            require(observed['InputSha256'] == sha and observed['CoverageStatus'] == 'applicable' and
                    observed['Status'] == observed['ExecutionStatus'] == 'pass' and
                    observed['ProductionEvaluation']['Outcome'] == 'accepted-to-eof',
                    'Fourth curated positive observation')
            observations.append(observed)
        exact(observations[0], observations[1], 'Fourth curated transport observation')
        evidence = []
        for key, name, rationale in links:
            rule = bykey[('production', key)]
            require(rule['Name'] == name and rule['Anchor'] == 'NT-' + name, 'Fourth curated rule identity')
            rule['CuratedFixtureIds'].append(identity)
            evidence.append(dict(Kind='production', Key=key, Name=name, Anchor=rule['Anchor'],
                Expectation='production-satisfied', RequiresValidation=False, Rationale=rationale))
        cases.append(dict(Ordinal=observations[0]['Ordinal'], Id=identity, Attributes=attrs,
            Catalog=catalog, Member=member, **identities[member],
            Citation=_index.citation(attrs, 'XML10-ed4', {}),
            OrdinaryObservation=observations[0], CappedObservation=observations[1], CuratedFixtureEvidence=evidence))
    require([c['Ordinal'] for c in cases] == sorted(c['Ordinal'] for c in cases), 'Fourth curated catalog order')
    return dict(SchemaVersion=1, Claim='Finite reviewed fixture relevance and supplied bounded observations; '
        'not exact original citation attribution, isolated rule proof, validity or conformance.', Inputs=inputs,
        ProcessingAxes=dict(Ordinary=ordinary['ProcessingAxes'], Capped=capped['ProcessingAxes']),
        ProductionPolicy=ordinary['ProductionPolicy'], EngineIdentity=ordinary['EngineIdentity'],
        HistoricalEditionAdjudication=ordinary['HistoricalEditionAdjudication'],
        Profiles=[dict(Id=profile['Id'], RecommendationUri=profile['RecommendationUri'],
                       SourceSha256=profile['SourceSha256'], Rules=rules, Cases=cases)])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('archive', 'ordinary', 'capped'):
        parser.add_argument('--' + name, required=True, type=Path)
    parser.add_argument('--registry', type=Path)
    parser.add_argument('--rule-index-output', type=Path)
    args = parser.parse_args()
    if (args.registry is None) != (args.rule_index_output is None):
        parser.error('--registry and --rule-index-output must be supplied together')
    try:
        raw = _original.read(args.archive)
        require(digest(raw) == _original.ARCHIVE, 'archive SHA256 pin')
        with zipfile.ZipFile(io.BytesIO(raw)) as archive:
            require(len(archive.infolist()) == 3697, 'archive member count')
            # Independently record exactly which catalog/DTD entity members the
            # fixed archive catalog parser reads, including the manifest itself.
            catalog_members = set()

            class CatalogArchive:
                def read(self, name):
                    catalog_members.add(name)
                    return archive.read(name)

            inventory = _original.catalog(CatalogArchive())
            require(sum(cohort_member(r['Attributes']) for r in inventory) == 309, 'absent VERSION cohort')
            verify_explicit_provenance(inventory)
            identities = {}
            for info in archive.infolist():
                if not info.is_dir():
                    data = archive.read(info)
                    identities[info.filename] = dict(Bytes=len(data), Sha256=digest(data))
        ordinary, ordinary_sha = load(args.ordinary, with_hash=True)
        capped, capped_sha = load(args.capped, with_hash=True)
        first, first_counts = verify(ordinary, False, inventory, identities, catalog_members)
        second, second_counts = verify(capped, True, inventory, identities, catalog_members)
        differences = compare(first, second)
        differences += ordinary['EngineIdentity'] != capped['EngineIdentity']
        for key in ('RoutingContract', 'EngineLabelSemantics'):
            differences += ordinary.get(key) != capped.get(key)
        differences += ordinary['Provenance']['SelectedSnapshot'] != capped['Provenance']['SelectedSnapshot']
        mismatches = sum(c['Status'] == 'fail' for c in first + second)
        failures = sum(c['Status'] == 'harness-error' for c in first + second)
        if args.rule_index_output is not None and not (mismatches or failures or differences):
            registry, registry_sha = _index.load(args.registry)
            result = fourth_rule_index(ordinary, capped, registry, inventory, identities,
                dict(OrdinarySha256=ordinary_sha, CappedSha256=capped_sha,
                     RegistrySha256=registry_sha, ArchiveSha256=digest(raw)))
            encoded = (json.dumps(result, indent=2, sort_keys=True) + '\n').encode()
            require(len(encoded) <= _index.OUTPUT_LIMIT, 'Fourth index output size limit')
            with args.rule_index_output.open('xb') as stream:
                stream.write(encoded)
        print(json.dumps(dict(IntegrityFailures=0, ObservedMismatches=mismatches,
              HarnessFailures=failures, TransportDifferences=differences,
              OrdinaryCounts=first_counts, CappedCounts=second_counts,
              Scope='Bounded original-byte syntax observations only; exclusions and nonexecution are not passes; no full compliance claim.'), sort_keys=True))
        return 1 if mismatches or failures or differences else 0
    except (RuntimeError, OSError, ValueError, KeyError, TypeError, AttributeError, zipfile.BadZipFile) as error:
        print(json.dumps(dict(IntegrityFailures=1, ObservedMismatches=None,
                              Error=str(error))), file=sys.stderr)
        return 2


if __name__ == '__main__':
    raise SystemExit(main())
