#!/usr/bin/env python3
"""Writes install-files.nsh: explicit install and uninstall commands for every published file."""
import os, sys
src, out = os.path.abspath(sys.argv[1]), sys.argv[2]
dirs = {}
for root, _, files in os.walk(src):
    dirs[os.path.relpath(root, src).replace('.', '', 1) if root == src else os.path.relpath(root, src)] = sorted(files)
win = lambda *p: '\\'.join(x.replace('/', '\\') for x in p if x)
with open(out, 'w', encoding='utf-8-sig') as f:
    f.write('!macro InstallFiles\n')
    for d in sorted(dirs):
        f.write(f'  SetOutPath "{win("$INSTDIR", d)}"\n')
        f.writelines(f'  File "{os.path.join(src, d, n)}"\n' for n in dirs[d])
    f.write('!macroend\n!macro UninstallFiles\n')
    for d in sorted(dirs, reverse=True):
        f.writelines(f'  Delete "{win("$INSTDIR", d, n)}"\n' for n in dirs[d])
        if d: f.write(f'  RMDir "{win("$INSTDIR", d)}"\n')
    f.write('!macroend\n')
print(sum(map(len, dirs.values())), 'files')
