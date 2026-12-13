"""Compare the Task await revision to the combined project controls."""
import argparse
from pathlib import Path
import runpy

HERE = Path(__file__).resolve().parent

if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--baseline', type=Path, default=HERE.parent / 'verification')
    parser.add_argument('--history', type=Path, default=HERE.parents[1] / 'p15/metadata')
    args = parser.parse_args()
    common = runpy.run_path(str(HERE.parent / 'attributes/checks.py'))
    common['check'](args.baseline, args.history, after=HERE / 'verification',
                    revision='2d8eb59cc187990a8738171961dec2440981c214', added=35)
