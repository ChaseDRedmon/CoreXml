"""Recreate the format of the archived review patches without depending on core.abbrev."""
import os
import re
import subprocess
import sys

# Only a text file's index header precedes the --- line. Git keeps full
# identifiers before GIT binary patch. Context and changed lines have a prefix.
TEXT_INDEX = re.compile(rb'^index ([0-9a-f]{7})[0-9a-f]{33}\.\.([0-9a-f]{7})[0-9a-f]{33}'
                        rb'( [0-7]{6})?(?=\n--- )', re.MULTILINE)


def review_patch(project, before, after, *paths):
    for rev in (before, after):
        if not re.fullmatch('[0-9a-f]{40}', rev):
            raise ValueError('Expected a full commit ID')
    data = subprocess.check_output([
        'git', '--no-pager', '--no-replace-objects', '--literal-pathspecs',
        '-c', 'core.fsmonitor=false', '-c', 'core.hooksPath=' + os.devnull,
        '-c', 'diff.suppressBlankEmpty=false', 'diff', '--no-ext-diff', '--no-textconv',
        '--binary', '--full-index', '--no-color', '--src-prefix=a/', '--dst-prefix=b/',
        '--diff-algorithm=myers', '--indent-heuristic', '--unified=3', '--inter-hunk-context=0',
        '--find-renames=50%', '-O' + os.devnull, before, after, '--', *paths
    ], cwd=project)
    return TEXT_INDEX.sub(rb'index \1..\2\3', data)


if __name__ == '__main__':
    if len(sys.argv) != 4:
        raise SystemExit('Usage: patch.py CHECKOUT BASE_COMMIT HEAD_COMMIT')
    sys.stdout.buffer.write(review_patch(*sys.argv[1:]))
