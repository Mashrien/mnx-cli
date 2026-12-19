#!/usr/bin/env python3
"""Focused NativeAOT CLI/provider check: RPF offsets and entry/decoded-byte ranges."""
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


with tempfile.TemporaryDirectory(prefix='mnx-range-check-') as temporary:
    root = Path(temporary)
    plugins = root / 'config/mnxarchiver/plugins/cli'
    plugins.mkdir(parents=True)
    shutil.copy2(plugin_path, plugins / plugin_path.name)
    environment = dict(os.environ, XDG_CONFIG_HOME=str(root / 'config'))

    def run(*arguments, fails=False):
        result = subprocess.run([str(cli), *map(str, arguments)], env=environment,
                                capture_output=True, text=True, timeout=30)
        assert (result.returncode != 0) == fails, (arguments, result.stdout, result.stderr)
        return result.stdout

    source = root / 'source'
    (source / 'nested').mkdir(parents=True)
    contents = {'z.bin': b'z-last\0' * 31, 'a.bin': bytes(range(256)) * 700,
                'nested/m.bin': b'middle' * 53}
    for name, data in contents.items():
        (source / name).write_bytes(data)
    archive = root / 'fixture.rpf'
    created = invoke('create', archivePath=str(archive), sources=[str(source)])
    entries = [entry for entry in created['entries'] if not entry['isDirectory']]
    assert sorted(entry['entryIndex'] for entry in entries) == [0, 1, 2]
    archive_bytes = archive.read_bytes()
    listing = run('--list', archive, '-r')
    assert 'Archive offset' in listing
    for entry in entries:
        relative = entry['path'].removeprefix('source/')
        expected = contents[relative]
        assert archive_bytes[entry['offset']:entry['offset'] + len(expected)] == expected
        assert f"0x{entry['offset']:016X}" in listing
        assert entry['storedSize'] >= len(expected)
    selected = [entry for entry in entries if entry['entryIndex'] <= 1]
    listed = run('--list', archive, '--erange=0:1')
    assert '2 entries.' in listed
    destination = root / 'selected'
    run('--extract', archive, destination, '--erange', '0:1')
    for entry in selected:
        assert (destination / entry['path']).read_bytes() == contents[entry['path'].removeprefix('source/')]
    omitted = next(entry for entry in entries if entry['entryIndex'] == 2)
    assert not (destination / omitted['path']).exists()
    run('--list', archive, '--erange=2:1', fails=True)
    run('--list', archive, '--erange=0:3', fails=True)

    member = next(entry for entry in entries if entry['path'].endswith('/a.bin'))
    part = root / 'part.bin'
    run('--extract', archive, member['path'], part, '--drange=0x100:128KiB')
    assert part.read_bytes() == contents['a.bin'][256:256 + 131072]
    run('--drange', archive, member['path'], '0', '1', part, fails=True)
    assert part.read_bytes() == contents['a.bin'][256:256 + 131072]
    run('--range', archive, member['path'], '0', '16', part, '--overwrite')
    assert part.read_bytes() == contents['a.bin'][:16]
    invalid = root / 'invalid.bin'
    run('--drange', archive, member['path'], member['size'], '1', invalid, fails=True)
    run('--drange', archive, member['path'], '0xFFFFFFFFFFFFFFFF', '1', invalid, fails=True)
    run('--extract', archive, destination, '--erange=0:1', '--drange=0:1', fails=True)
    assert not invalid.exists()
    run('--drange', archive, member['path'], member['size'], '0', root / 'empty.bin')
    assert (root / 'empty.bin').stat().st_size == 0

    # Independently construct a clear DEFLATE RPF slot (no encryption or keys).
    decoded = bytes(range(251)) * 1400
    compressor = zlib.compressobj(wbits=-15)
    compressed = compressor.compress(decoded) + compressor.flush()
    padded = (len(compressed) + 15) & ~15
    image = bytearray(128 + padded)
    image[:4] = b'9FPR'
    struct.pack_into('<II', image, 4, 128, 128)
    struct.pack_into('<H', image, 32, 1)
    struct.pack_into('<I', image, 36, 1)
    image[44:46] = bytes([1, 1])
    struct.pack_into('<QIIH', image, 64, 0x4eaa16dd829995bc, 1, 0, 16)
    struct.pack_into('<IIQ', image, 96, padded // 16, 8, len(decoded))
    image[110:112] = bytes([255, 1])
    image[128:128 + len(compressed)] = compressed
    packed_archive = root / 'compressed.rpf'
    packed_archive.write_bytes(image)
    packed_entry = invoke('open', archivePath=str(packed_archive))['entries'][0]
    assert packed_entry['offset'] == 128
    run('--drange', packed_archive, packed_entry['path'], 4097, 200000, root / 'decoded.bin')
    assert (root / 'decoded.bin').read_bytes() == decoded[4097:204097]
    print('PASS: native offsets, entry ranges, stored/compressed data ranges, boundaries, and overwrite validation')
