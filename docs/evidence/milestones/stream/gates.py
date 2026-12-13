"""Compare the streaming numeric reader to the combined project controls."""
import argparse
from pathlib import Path
import runpy

HERE = Path(__file__).resolve().parent

if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--checks', type=Path, default=HERE.parent / 'attributes/checks.py')
    parser.add_argument('--baseline', type=Path, default=HERE.parent / 'verification')
    parser.add_argument('--history', type=Path, default=HERE.parents[1] / 'p15/metadata')
    args = parser.parse_args()
    common = runpy.run_path(str(args.checks))
    common['check'](args.baseline, args.history, after=HERE / 'verification',
                    revision='42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82', added=35, serializer_added=22)
