#!/usr/bin/env python3
"""Focused native CLI/provider check for --rpf commands and nested raw-byte access."""
import ctypes
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import zlib

cli = Path(sys.argv[1]).resolve()
plugin_path = Path(sys.argv[2]).resolve()
module = ctypes.CDLL(str(plugin_path))
request = module.mnx_plugin_request
request.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_void_p,
                    ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(ctypes.c_int)]
request.restype = ctypes.c_int
release = module.mnx_plugin_release
release.argtypes = [ctypes.c_void_p]


def invoke(operation, **fields):
    message = json.dumps(dict(operation=operation, hostVersion='3.1.0',
                              minPluginVersion='1.0.0', maxPluginVersion='2.1.999.65535',
                              **fields)).encode()
    buffer = ctypes.create_string_buffer(message)
    response = ctypes.c_void_p()
    size = ctypes.c_int()
    try:
        status = request(buffer, len(message), None, None, ctypes.byref(response), ctypes.byref(size))
        assert status == 0 and response.value and size.value > 0
        result = json.loads(ctypes.string_at(response, size.value))
        assert not result.get('error'), result
        return result
    finally:
        if response.value:
            release(response)


def compressed_rpf(data):
    # Independent clear RPF9 fixture: one DEFLATE member typed as a nested RPF.
    compressor = zlib.compressobj(wbits=-15)
    compressed = compressor.compress(data) + compressor.flush()
    padded = (len(compressed) + 15) & ~15
    image = bytearray(128 + padded)
    image[:4] = b'9FPR'
    struct.pack_into('<II', image, 4, 128, 128)
    struct.pack_into('<H', image, 32, 1)
    struct.pack_into('<I', image, 36, 1)
    image[44:46] = bytes([1, 1])
    struct.pack_into('<QIIH', image, 64, 0x4eaa16dd829995bc, 1, 0, 16)
    struct.pack_into('<IIQ', image, 96, padded // 16, 8, len(data))
    image[110:112] = bytes([0, 1])
    image[128:128 + len(compressed)] = compressed
    return bytes(image)


with tempfile.TemporaryDirectory(prefix='mnx-rpf-commands-') as temporary:
    root = Path(temporary)
    plugins = root / 'config/mnxarchiver/plugins/cli'
    plugins.mkdir(parents=True)
    shutil.copy2(plugin_path, plugins / plugin_path.name)
    environment = dict(os.environ, XDG_CONFIG_HOME=str(root / 'config'))

    def run(*arguments, fails=False):
        result = subprocess.run([str(cli), *map(str, arguments)], env=environment,
                                capture_output=True, timeout=30)
        assert (result.returncode != 0) == fails, (arguments, result.stdout[:1000], result.stderr)
        return result.stdout

    assert b'--rpf' in run('--help')
    assert b'--getdspan' in run('--rpf', '--help')
    source = root / 'source'
    (source / 'nested').mkdir(parents=True)
    contents = {'z.bin': b'z-last\0' * 31, 'a file.bin': bytes(range(256)) * 1200,
                'nested/m.bin': b'middle' * 53}
    for name, data in contents.items():
        (source / name).write_bytes(data)
    archive = root / 'fixture.rpf'
    created = invoke('create', archivePath=str(archive), sources=[str(source)])
    entries = [entry for entry in created['entries'] if not entry['isDirectory']]
    raw = archive.read_bytes()
    assert sorted(entry['entryIndex'] for entry in entries) == [0, 1, 2]
    rows = run('--rpf', archive, '--erange', '0:1')
    assert b'2 entries.' in rows
    for entry in entries:
        index = entry['entryIndex']
        span = f"{entry['offset']}:{entry['storedSize']}\n".encode()
        assert run('--rpf', archive, '--getdspan', f'index:{index}') == span
        assert run('--rpf', archive, '--getdspan', f"name:{entry['path']}") == span
        assert run('--rpf', archive, '--getdspan', f"id:{entry['entryId']}") == span
        assert run('--rpf', archive, '--getename', f'index:{index}') == (entry['path'] + '\n').encode()
        assert run('--rpf', archive, '--geteindex', f"name:{entry['path']}") == f'{index}\n'.encode()
        location = f"loc:0x{entry['offset']:x}"
        assert run('--rpf', archive, '--getename', location) == (entry['path'] + '\n').encode()
        assert run('--rpf', archive, '--geteindex', location) == f'{index}\n'.encode()
        end_location = entry['offset'] + entry['storedSize'] - 1
        assert run('--rpf', archive, '--geteindex', f'loc:{end_location}') == f'{index}\n'.encode()
    assert run('--rpf', archive, '--drange', '0:64') == raw[:64]
    assert run('--rpf', archive, '--drange=0x80:1k') == raw[128:1152]
    assert run('--rpf', archive, '--drange', '0:200k') == raw[:204800]
    assert run('--rpf', archive, '--drange', f'{len(raw)}:0') == b''
    assert b'm.bin' in run('--rpf', archive, '--list', '/source/nested/')
    assert b'a file.bin' not in run('--rpf', archive, '--list')
    assert b'a file.bin' in run('--rpf', archive, '--list', '-r')
    run('--rpf', archive, '--erange', '2:1', fails=True)
    run('--rpf', archive, '--erange', '0:3', fails=True)
    run('--rpf', archive, '--getename', 'loc:0', fails=True)
    run('--rpf', archive, '--geteindex', 'name:absent', fails=True)
    assert run('--rpf', archive, '--drange', f'{len(raw)}:1', fails=True) == b''
    assert run('--rpf', archive, '--drange', '0:0xffffffffffffffff', fails=True) == b''
    run('--list', archive, '--erange=0:1', fails=True)
    run('--extract', archive, entries[0]['path'], root / 'unused', '--drange=0:1', fails=True)
    run('--drange', archive, entries[0]['path'], 0, 1, root / 'unused', fails=True)

    # Traverse a stored parent, then two compressed parents without temp extraction.
    outer_source = root / 'outer'
    (outer_source / 'node').mkdir(parents=True)
    (outer_source / 'node/inner.rpf').write_bytes(raw)
    (outer_source / 'node/fake.rpf').write_bytes(b'not an archive')
    outer = root / 'outer.rpf'
    invoke('create', archivePath=str(outer), sources=[str(outer_source)])
    nested = str(outer) + '/outer/node/inner.rpf'
    assert run('--rpf', nested, '--drange', '0:200k') == raw[:204800]
    assert run('--rpf', nested, '--erange', '0:1') == rows
    run('--rpf', str(outer) + '/outer/node/fake.rpf', '--list', fails=True)
    packed = root / 'compressed.rpf'
    packed.write_bytes(compressed_rpf(raw))
    packed_entry = invoke('open', archivePath=str(packed))['entries'][0]
    nested_packed = str(packed) + '/' + packed_entry['path']
    assert run('--rpf', nested_packed, '--drange', '0x80:200k') == raw[128:204928]
    assert run('--rpf', nested_packed, '--erange', '0:1') == rows
    first = entries[0]
    assert run('--rpf', nested_packed, '--getdspan', f"index:{first['entryIndex']}") == f"{first['offset']}:{first['storedSize']}\n".encode()
    double_packed = root / 'double.rpf'
    double_packed.write_bytes(compressed_rpf(packed.read_bytes()))
    second = invoke('open', archivePath=str(double_packed))['entries'][0]
    nested_twice = str(double_packed) + '/' + second['path'] + '/' + packed_entry['path']
    assert run('--rpf', nested_twice, '--drange', '0:64') == raw[:64]
    assert run('--rpf', nested_twice, '--erange', '0:1') == rows
    # The original decoded-member range command remains supported.
    run('--range', packed, packed_entry['path'], 4097, 200000, root / 'decoded.bin')
    assert (root / 'decoded.bin').read_bytes() == raw[4097:204097]
    print('PASS: provider dispatch, RPF selectors/spans/raw ranges, nested stored/compressed archives, and removed generic options')
