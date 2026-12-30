#!/usr/bin/env python3
"""Check the shared CLI host and interactive sessions using only synthetic archives."""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import pickle
import shutil
import subprocess
import tempfile
import zlib

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('mnx', type=Path)
parser.add_argument('mnxi', type=Path)
parser.add_argument('scarlett', type=Path)
parser.add_argument('rpa', type=Path)
parser.add_argument('--fixtures', type=Path, help='Keep synthetic fixtures for a GUI host check.')
args = parser.parse_args()


def create_rpf(path, source):
    module = ctypes.CDLL(str(args.scarlett.resolve()))
    request = module.mnx_plugin_request
    request.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_void_p,
                       ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(ctypes.c_int)]
    request.restype = ctypes.c_int
    release = module.mnx_plugin_release
    release.argtypes = [ctypes.c_void_p]
    message = json.dumps(dict(operation='create', hostVersion='3.1.0',
                             minPluginVersion='1.0.0', maxPluginVersion='2.1.999.65535',
                             archivePath=str(path), sources=[str(source)])).encode()
    buffer = ctypes.create_string_buffer(message)
    response = ctypes.c_void_p()
    length = ctypes.c_int()
    try:
        status = request(buffer, len(message), None, None, ctypes.byref(response), ctypes.byref(length))
        assert status == 0 and response.value and length.value > 0
        result = json.loads(ctypes.string_at(response, length.value))
        assert not result.get('error'), result
    finally:
        if response.value:
            release(response)


def create_rpa(path, contents):
    header_size = len(b'RPA-3.0 0000000000000000 00000000\n')
    payload = bytearray()
    index = {}
    for name, data in contents.items():
        index[name] = [(header_size + len(payload), len(data), b'')]
        payload.extend(data)
    index_offset = header_size + len(payload)
    header = f'RPA-3.0 {index_offset:016x} 00000000\n'.encode()
    path.write_bytes(header + payload + zlib.compress(pickle.dumps(index, protocol=2)))


with tempfile.TemporaryDirectory(prefix='mnxi-plugins-') as temporary:
    work = Path(temporary)
    fixtures = args.fixtures.resolve() if args.fixtures else work / 'fixtures'
    fixtures.mkdir(parents=True, exist_ok=True)
    source = fixtures / 'source'
    (source / 'nested').mkdir(parents=True, exist_ok=True)
    contents = {'hello world.txt': b'hello synthetic archive\n' * 12,
                'nested/unicode café.txt': b'nested fixture\n', 'other.bin': bytes(range(256)),
                '11111111-2222-3333-4444-555555555555': b'a literal GUID-shaped name'}
    for name, data in contents.items():
        (source / name).write_bytes(data)
    rpf = fixtures / 'fixture.rpf'
    rpa = fixtures / 'fixture.rpa'
    create_rpf(rpf, source)
    create_rpa(rpa, {'source/' + name: data for name, data in contents.items()})
    plugins = work / 'config/mnxarchiver/plugins'
    (plugins / 'cli').mkdir(parents=True)
    shutil.copy2(args.scarlett, plugins / 'cli' / args.scarlett.name)
    shutil.copy2(args.rpa, plugins / args.rpa.name)
    environment = dict(os.environ, XDG_CONFIG_HOME=str(work / 'config'))
    environment.pop('MNX_RPF9_EXECUTABLE', None)

    def run(executable, *parameters, commands='', errors=False):
        result = subprocess.run([str(executable.resolve()), *map(str, parameters)],
                                input=commands, text=True, capture_output=True,
                                env=environment, timeout=30)
        assert result.returncode == 0, (result.stdout, result.stderr)
        if not errors:
            assert not result.stderr, result.stderr
        return result

    startup = run(args.mnxi, commands='plugins\nhelp\nrpf --help\nquit\n')
    assert 'Xbox Scarlett' in startup.stdout and 'Ren\'Py RPA' in startup.stdout
    assert '--getename' in startup.stdout and 'range PATH' in startup.stdout
    assert 'Xbox Scarlett' in run(args.mnx, '--plugins').stdout

    for archive in (rpf, rpa):
        before = hashlib.sha256(archive.read_bytes()).digest()
        output = work / archive.suffix[1:]
        output.mkdir()
        session = run(args.mnxi, archive, commands=f'''cd source
pwd
list
list -r
search HELLO
info
extract "hello world.txt" "{output / 'single.txt'}"
extract 11111111-2222-3333-4444-555555555555 "{output / 'literal-name.txt'}"
range "hello world.txt" 3 17 "{output / 'range.bin'}"
extract "{output / 'tree'}" --extlist="hello world.txt,nested/*"
cd nested
pwd
extract "unicode café.txt" "{output / 'nested.txt'}"
cd ..
cd ../source
rpf --help
pwd
close
quit
''')
        assert '/source/nested' in session.stdout and '/source' in session.stdout
        assert 'hello world.txt' in session.stdout
        assert (output / 'single.txt').read_bytes() == contents['hello world.txt']
        assert (output / 'literal-name.txt').read_bytes() == contents['11111111-2222-3333-4444-555555555555']
        assert (output / 'range.bin').read_bytes() == contents['hello world.txt'][3:20]
        assert (output / 'nested.txt').read_bytes() == contents['nested/unicode café.txt']
        assert (output / 'tree/source/hello world.txt').read_bytes() == contents['hello world.txt']
        assert (output / 'tree/source/nested/unicode café.txt').read_bytes() == contents['nested/unicode café.txt']
        # Failures retain the current plugin and directory; MNX-only actions fail clearly.
        failure = run(args.mnxi, archive, errors=True, commands=f'''cd source
open "{work / 'absent.rpf'}"
cd "hello world.txt"
extract "hello world.txt" "{output / 'single.txt'}"
verify
delete "hello world.txt"
add "{source / 'other.bin'}"
compact
pwd
list
extract "hello world.txt" "{output / 'single.txt'}" --overwrite
close
pwd
quit
''')
        assert 'requires an MNX archive' in failure.stderr
        assert 'No archive is open' in failure.stderr and '/source' in failure.stdout
        assert hashlib.sha256(archive.read_bytes()).digest() == before
        assert (output / 'single.txt').read_bytes() == contents['hello world.txt']
        run(args.mnx, '--list', archive, '-r')
        run(args.mnx, '--extract', archive, 'source/hello world.txt', output / 'cli.txt')
        assert (output / 'cli.txt').read_bytes() == contents['hello world.txt']

    # Switching between a built-in archive and a module must reset the navigation root.
    native = work / 'native.mnx'
    switched = run(args.mnxi, commands=f'''create "{native}"
open "{rpf}"
cd source
open "{native}"
pwd
info
open "{rpa}"
pwd
list
quit
''')
    assert 'source' in switched.stdout
    print('PASS: mnx/mnxi plugin discovery, provider help, navigation, search, extraction, ranges, recovery and session switching')
