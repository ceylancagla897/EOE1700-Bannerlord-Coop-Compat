Server Main_map (not shipped)
=============================
The dedicated server needs a stripped copy of Europe1700's Main_map
(navmesh + atmosphere, no entities/terrain meshes). That map is derived
from Empires of Europe 1700 and is not included in this repository.

Build it from your own Europe1700 install:

  python tools\make_server_map.py ^
    "<Bannerlord>\Modules\Europe1700" ^
    "<this-repo>\server\Module_DedicatedServer.EOE1700Compat"

Then copy the whole DedicatedServer.EOE1700Compat folder into the
Co-op server kit's engine\Modules\.
