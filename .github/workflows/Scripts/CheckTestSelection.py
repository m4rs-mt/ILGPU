## ---------------------------------------------------------------------------------------
##                                        ILGPU
##                           Copyright (c) 2026 ILGPU Project
##                                    www.ilgpu.net
##
## File: CheckTestSelection.py
##
## This file is part of ILGPU and is distributed under the University of Illinois Open
## Source License. See LICENSE.txt for details.
## ---------------------------------------------------------------------------------------

"""Checks that the jobs of ci.yml select every test of ILGPUC.Tests exactly once.

The jobs run ILGPUC.Tests with `dotnet test --filter` on traits. The script lets
`dotnet test --list-tests` list the tests of every job's filter, and of no
filter, and fails if a test is selected by no job or by several jobs. Selected
is not run: a test without a GPU trait that needs a GPU skips in test-cpu, which
ILGPU_TEST_NO_GPU_SKIPS turns into a failure there. Needs the built test
project (`dotnet build`), and only the Python standard library.
"""

import argparse
import collections
import concurrent.futures
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
PROJECT = 'Src/ILGPUC.Tests/ILGPUC.Tests.csproj'

# The most tests that are reported one by one per error
MAX_REPORTED = 50


def get_job_filters(workflow: Path) -> dict:
    """Returns the filter (or None) of every job that runs ILGPUC.Tests."""
    filters = {}
    job = None
    command = None
    in_jobs = False
    for line in workflow.read_text(encoding='utf-8').splitlines():
        if line.lstrip().startswith('#'):
            continue
        if line.startswith('jobs:'):
            in_jobs = True
            continue
        match = re.match(r'^  ([A-Za-z0-9_-]+):\s*$', line)
        if in_jobs and match:
            job = match.group(1)
            continue
        # Collect a dotnet test command of the project and its continuation lines
        if command is None and re.search(
                r'dotnet test \S*' + re.escape(PROJECT), line):
            command = ''
        if command is not None:
            command += line
            if line.rstrip().endswith('\\'):
                continue
            if job in filters:
                sys.exit(f'##[error]{workflow}: job {job} runs the tests twice')
            match = re.search(r'--filter "([^"]*)"', command)
            filters[job] = match.group(1) if match else None
            command = None
    return filters


def list_tests(project: Path, test_filter) -> collections.Counter:
    """Returns the display names of the tests that the filter selects."""
    args = ['dotnet', 'test', str(project), '--no-build', '--no-restore',
            '--list-tests']
    if test_filter is not None:
        args += ['--filter', test_filter]
    result = subprocess.run(args, capture_output=True, text=True, check=False)
    if result.returncode != 0:
        sys.exit(f'##[error]{" ".join(args)} failed:\n'
                 f'{result.stdout}{result.stderr}')
    lines = result.stdout.splitlines()
    marker = 'The following Tests are available:'
    start = lines.index(marker) + 1 if marker in lines else len(lines)
    return collections.Counter(
        line.strip() for line in lines[start:] if line.startswith('    '))


def report(title: str, tests: list) -> None:
    """Reports the given tests as errors."""
    print(f'##[error]{title}: {len(tests)} tests')
    for test in tests[:MAX_REPORTED]:
        print(f'##[error]  {test}')
    if len(tests) > MAX_REPORTED:
        print(f'##[error]  ... and {len(tests) - MAX_REPORTED} more')


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('--workflow', type=Path,
                        default=ROOT / '.github/workflows/ci.yml',
                        help='The workflow that runs the tests')
    parser.add_argument('--project', type=Path, default=ROOT / PROJECT,
                        help='The built test project')
    args = parser.parse_args()

    filters = get_job_filters(args.workflow)
    if not filters:
        print(f'##[error]{args.workflow}: no job runs {PROJECT}')
        return 1

    # Every listing discovers the tests again, so they run in parallel
    with concurrent.futures.ThreadPoolExecutor(max_workers=4) as executor:
        all_future = executor.submit(list_tests, args.project, None)
        job_futures = {
            job: executor.submit(list_tests, args.project, test_filter)
            for job, test_filter in filters.items()
        }
        all_tests = all_future.result()
        job_tests = {job: f.result() for job, f in job_futures.items()}

    # Theories whose rows have equal display names are listed several times, so
    # every name must be selected as often as it is listed
    selected = collections.Counter()
    failed = False
    for job, tests in job_tests.items():
        print(f'{job:24s} {sum(tests.values()):6d}  {filters[job]}')
        selected.update(tests)
        if not tests:
            print(f'##[error]job {job} selects no tests')
            failed = True

    unselected = sorted(t for t, n in all_tests.items() if selected[t] < n)
    duplicates = sorted(
        f'{t} ({", ".join(j for j, s in job_tests.items() if t in s)})'
        for t, n in all_tests.items() if selected[t] > n)
    unknown = sorted(t for t in selected if t not in all_tests)
    print(f'total {sum(all_tests.values())}, unselected {len(unselected)}, '
          f'selected several times {len(duplicates)}, unknown {len(unknown)}')
    for title, tests in [
            ('Tests selected by no job', unselected),
            ('Tests selected by several jobs', duplicates),
            ('Tests selected by a job but not listed without a filter', unknown)]:
        if tests:
            report(title, tests)
            failed = True
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
