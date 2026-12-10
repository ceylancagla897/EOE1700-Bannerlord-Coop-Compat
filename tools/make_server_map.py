#!/usr/bin/env python3
"""Builds the server-only Main_map for DedicatedServer.EOE1700Compat from your own Empires of Europe 1700 install.

The full Europe1700 world-map scene cannot load on the Co-op dedicated server (it references ~12k meshes and prefabs
the server has no assets for). The server only needs the map's paths, levels, environment and navmesh, so this
script copies Europe1700's Main_map and strips it the same way Co-op strips the vanilla map:
  - <entities> ... </entities>  -> emptied
  - <terrain> ... </terrain>    -> removed
  - line endings converted to LF
  - navmesh.bin and atmosphere.xml are copied unchanged.

usage: python make_server_map.py "<...>\\Modules\\Europe1700" "<...>\\Modules\\DedicatedServer.EOE1700Compat"
"""
import os, re, shutil, sys

def main(eoe_dir, compat_dir):
    src = os.path.join(eoe_dir, "SceneObj", "Main_map")
    dst = os.path.join(compat_dir, "SceneObj", "Main_map")
    os.makedirs(dst, exist_ok=True)
    data = open(os.path.join(src, "scene.xscene"), "rb").read().replace(b"\r\n", b"\n")
    data, n1 = re.subn(rb"(\n\t<entities>).*?(\n\t</entities>)", rb"\1\2", data, count=1, flags=re.S)
    data, n2 = re.subn(rb"\n\t<terrain[ >].*?\n\t</terrain>", b"", data, count=1, flags=re.S)
    if n1 != 1 or n2 != 1:
        sys.exit("unexpected scene.xscene layout (entities=%d terrain=%d), nothing written" % (n1, n2))
    open(os.path.join(dst, "scene.xscene"), "wb").write(data)
    for f in ("navmesh.bin", "atmosphere.xml"):
        shutil.copyfile(os.path.join(src, f), os.path.join(dst, f))
    print("written:", dst)

if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
