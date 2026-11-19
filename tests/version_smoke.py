#!/usr/bin/env python3
"""Report the loaded engine version and handle missing-engine diagnostics."""
import os
from pathlib import Path
import re
import subprocess
import sys

mnx = Path(sys.argv[1]).resolve()
mnxi = Path(sys.argv[2]).resolve()
environment = dict(os.environ)

def run(executable, *arguments, commands='', env=environment):
    return subprocess.run([str(executable), *arguments], input=commands, text=True,
                          capture_output=True, timeout=10, env=env)

versions = []
engine_versions = []
for executable, name in ((mnx, 'mnx'), (mnxi, 'mnxi')):
    result = run(executable, '--version')
    assert result.returncode == 0, (result.stdout, result.stderr)
    match = re.fullmatch(name + r' (\d+\.\d+\.\d+-alpha\.\d+)\nMNXFile (\d+\.\d+\.\d+-alpha\.\d+)\n', result.stdout)
    assert match, result.stdout
    versions.append(match[1])
    engine_versions.append(match[2])
    assert run(executable, '-V').stdout == result.stdout
    missing = dict(environment, MNXFILE_NATIVE_LIBRARY='/missing/mnx-version-native.so')
    failed = run(executable, '--version', env=missing)
    assert failed.returncode == 1 and failed.stdout == f'{name} {match[1]}\nMNXFile unavailable\n', failed
    assert 'Cannot read the installed MNXFile library version' in failed.stderr
    help_output = run(executable, '--help', env=missing)
    assert help_output.returncode == 0 and '-V, --version' in help_output.stdout
    assert run(executable, '-h', env=missing).stdout == help_output.stdout
    assert run(executable, '--version', 'unexpected').returncode == 1
assert versions[0] == versions[1], versions
assert engine_versions[0] == engine_versions[1], engine_versions
result = run(mnx, '--interactive', '--version')
assert result.returncode == 0 and result.stdout == f'mnxi {versions[1]}\nMNXFile {engine_versions[1]}\n', (result.stdout, result.stderr)
result = run(mnxi, commands='version\n--version\n-V\nquit\n')
assert result.returncode == 0 and result.stdout.count('MNXFile ' + engine_versions[1]) == 3, result
result = run(mnx, '-i')
assert result.returncode == 0, (result.stdout, result.stderr)
result = run(mnx, '-i', '--invalid')
assert result.returncode == 1, (result.stdout, result.stderr)
for invalid in ('version', 'help', 'list', '-interactive', '/i'):
    assert run(mnx, invalid).returncode == 1, invalid
print('PASS: program and installed-engine versions, shortcuts, help alignment, session/forwarded versions and missing-engine diagnostics')
