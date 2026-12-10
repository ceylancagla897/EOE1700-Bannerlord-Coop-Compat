Europe1700 server overlay
=========================
This folder used to hold patched Europe1700 files. They are NOT shipped in the
public repository (they belong to the Empires of Europe 1700 team).

On your PC, build them from your own Europe1700 install:

  1. Copy Modules\Europe1700 into the Co-op dedicated server kit:
       <kit>\engine\Modules\Europe1700
  2. Run:
       python tools\patch_europe1700_server.py "<kit>\engine\Modules\Europe1700"
     That edits SubModule.xml / project.mbproj / items_guns.xml, copies the
     needed DLLs into bin\Win64_Shipping_Server, renames Prefabs, and installs
     EOE1700ServerShim.dll as the first submodule.
  3. Build the shim first if needed:
       dotnet build server\shim\EOE1700ServerShim.csproj -c Release
