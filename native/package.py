"""Assemble one Linux server archive rooted at game/csgo."""
from pathlib import Path
from sys import argv
from zipfile import ZipFile, ZIP_DEFLATED

with ZipFile(argv[1]) as plugin, ZipFile(argv[2], 'w', ZIP_DEFLATED) as server:
    for name in plugin.namelist():
        server.writestr('addons/swiftlys2/plugins/' + name, plugin.read(name))
    server.write('build/timer/matchtimer.so', 'addons/sws2-matchtimer/matchtimer.so')
    server.writestr('addons/metamod/sws2-matchtimer.vdf',
                    '"Metamod Plugin"\n{\n    "file" "addons/sws2-matchtimer/matchtimer.so"\n}\n')
with ZipFile(argv[2]) as server:
    assert server.testzip() is None
    assert server.read('addons/sws2-matchtimer/matchtimer.so').startswith(b'\x7fELF')
    assert server.read('addons/swiftlys2/plugins/sws2-cs2match/sws2-cs2match.dll').startswith(b'MZ')
