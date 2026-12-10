#!/usr/bin/env python3
"""Applies the server-side changes to a COPY of Empires of Europe 1700 for the Co-op dedicated server.

Run it on the Europe1700 folder inside <Co-op kit>\\engine\\Modules (never on your game's own copy).
Changes (verified against Europe1700 v1.4.7.1 and v1.5.7.1):
  SubModule.xml
    - inserts EOE1700ServerShim as the FIRST submodule (Harmony resolver for Co-op 0.1.8)
    - BattleArtilleryReworked: tagged DedicatedServerType=none (battles run on the clients)
    - ClansResourceAdder, Customizable Clan Tier: DedicatedServerType=none removed (campaign logic)
  ModuleData/project.mbproj
    - action_sets.xml and collision_infos.xml entries removed
  ModuleData/items/items_guns.xml
    - bs_throwing_bomb stack_amount 2 -> 8 (same as the client module's eoe_coop_items.xslt)
  bin/Win64_Shipping_Server/
    - EoE DLLs copied from bin/Win64_Shipping_Client (see SERVER_FILES)
    - EOE1700ServerShim.dll copied from this repo's server/shim build output
  Prefabs renamed to _Prefabs_disabled_on_server (missing models crash the server).

usage: python patch_europe1700_server.py "<kit>\\engine\\Modules\\Europe1700"
"""
import os, re, shutil, sys

SERVER_FILES = ["Bannerlord.EOEPatches.dll", "BattleArtilleryReworked.dll", "ClansResourceAdder.dll",
                "CustomizableClanTier.dll", "Europe1700.dll", "RF_BattleAI.dll", "conf_clans_resource_adder.xml"]
OPTIONAL_SERVER_FILES = ["EOE.CampaignAI.dll", "EOE.Configuration.dll"]

SHIM_BLOCK = (
    b"\n<SubModule>\n"
    b"  <Name value=\"EOE1700 Server Resolver\" />\n"
    b"  <DLLName value=\"EOE1700ServerShim.dll\" />\n"
    b"  <SubModuleClassType value=\"EOE1700ServerShim.ResolverSubModule\" />\n"
    b"</SubModule>\n"
)

def edit(path, pairs):
    data = open(path, "rb").read()
    for old, new in pairs:
        if data.count(old) != 1:
            if data.count(old) == 0 and (not new or data.count(new) >= 1):
                continue  # already applied
            sys.exit("%s: expected text not found, file not changed:\n%r" % (path, old[:120]))
        data = data.replace(old, new)
    open(path, "wb").write(data)
    print("patched", path)

def ensure_shim_submodule(path):
    data = open(path, "rb").read()
    if b"EOE1700ServerShim.ResolverSubModule" in data:
        print("shim submodule already present:", path)
        return
    m = re.search(br"<SubModules>\s*", data)
    if not m:
        sys.exit("%s: <SubModules> not found" % path)
    data = data[:m.end()] + SHIM_BLOCK + data[m.end():]
    open(path, "wb").write(data)
    print("shim submodule inserted:", path)

def find_shim_dll():
    here = os.path.dirname(os.path.abspath(__file__))
    candidates = [
        os.path.join(here, "..", "server", "shim", "EOE1700ServerShim.dll"),
        os.path.join(here, "..", "server", "shim", "bin", "Release", "netstandard2.1", "EOE1700ServerShim.dll"),
    ]
    for c in candidates:
        c = os.path.normpath(c)
        if os.path.isfile(c):
            return c
    return None

def main(d):
    sm = os.path.join(d, "SubModule.xml")
    ensure_shim_submodule(sm)
    edit(sm, [
        (b'<SubModuleClassType value="BattleArtilleryReworked.SubModule" />\r\n      <Tags />',
         b'<SubModuleClassType value="BattleArtilleryReworked.SubModule" />\r\n      <Tags>\r\n        <Tag key="DedicatedServerType" value="none" />\r\n      </Tags>'),
        (b'<SubModuleClassType value="BattleArtilleryReworked.SubModule" />\n      <Tags />',
         b'<SubModuleClassType value="BattleArtilleryReworked.SubModule" />\n      <Tags>\n        <Tag key="DedicatedServerType" value="none" />\n      </Tags>'),
        (b'<SubModuleClassType value="ClansResourceAdder.MySubModule"/>\r\n            <Tags>\r\n                <Tag key="DedicatedServerType" value="none" />',
         b'<SubModuleClassType value="ClansResourceAdder.MySubModule"/>\r\n            <Tags>\r\n                '),
        (b'<SubModuleClassType value="ClansResourceAdder.MySubModule"/>\n            <Tags>\n                <Tag key="DedicatedServerType" value="none" />',
         b'<SubModuleClassType value="ClansResourceAdder.MySubModule"/>\n            <Tags>\n                '),
        (b'<SubModuleClassType value="CustomizableClanTier.SubModule"/>\r\n\t\t<Tags>\r\n\t\t\t<Tag key="DedicatedServerType" value="none" />',
         b'<SubModuleClassType value="CustomizableClanTier.SubModule"/>\r\n\t\t<Tags>\r\n\t\t\t'),
        (b'<SubModuleClassType value="CustomizableClanTier.SubModule"/>\n\t\t<Tags>\n\t\t\t<Tag key="DedicatedServerType" value="none" />',
         b'<SubModuleClassType value="CustomizableClanTier.SubModule"/>\n\t\t<Tags>\n\t\t\t'),
    ])
    edit(os.path.join(d, "ModuleData", "project.mbproj"), [
        (b'  <file id="soln_action_sets" name="ModuleData/action_sets.xml" type="action_set" />\r\n', b''),
        (b'  <file id="soln_action_sets" name="ModuleData/action_sets.xml" type="action_set" />\n', b''),
        (b'  <file id="soln_collision_infos" name="ModuleData/collision_infos.xml" type="collision_infos" />\r\n', b''),
        (b'  <file id="soln_collision_infos" name="ModuleData/collision_infos.xml" type="collision_infos" />\n', b''),
    ])
    pm = os.path.join(d, "ModuleData", "project.mbproj")
    data = open(pm, "rb").read()
    if not data.endswith(b"\n"):
        open(pm, "wb").write(data + b"\n")
    edit(os.path.join(d, "ModuleData", "items", "items_guns.xml"), [
        (b'item_holsters="throwing_stone:throwing_stone_2" value="1500" is_merchandise="true">\r\n    <ItemComponent>\r\n      <Weapon weapon_class="Stone" ammo_class="Stone" position="0.02, -.04, 0.01" stack_amount="2"',
         b'item_holsters="throwing_stone:throwing_stone_2" value="1500" is_merchandise="true">\r\n    <ItemComponent>\r\n      <Weapon weapon_class="Stone" ammo_class="Stone" position="0.02, -.04, 0.01" stack_amount="8"'),
        (b'item_holsters="throwing_stone:throwing_stone_2" value="1500" is_merchandise="true">\n    <ItemComponent>\n      <Weapon weapon_class="Stone" ammo_class="Stone" position="0.02, -.04, 0.01" stack_amount="2"',
         b'item_holsters="throwing_stone:throwing_stone_2" value="1500" is_merchandise="true">\n    <ItemComponent>\n      <Weapon weapon_class="Stone" ammo_class="Stone" position="0.02, -.04, 0.01" stack_amount="8"'),
    ])
    src = os.path.join(d, "bin", "Win64_Shipping_Client"); dst = os.path.join(d, "bin", "Win64_Shipping_Server")
    os.makedirs(dst, exist_ok=True)
    for f in SERVER_FILES:
        shutil.copy2(os.path.join(src, f), dst)
    for f in OPTIONAL_SERVER_FILES:
        if os.path.exists(os.path.join(src, f)):
            shutil.copy2(os.path.join(src, f), dst)
    print("DLLs copied to", dst)
    shim = find_shim_dll()
    if shim is None:
        sys.exit("EOE1700ServerShim.dll not found. Build server\\shim\\EOE1700ServerShim.csproj first.")
    shutil.copy2(shim, os.path.join(dst, "EOE1700ServerShim.dll"))
    print("shim copied:", shim)
    p = os.path.join(d, "Prefabs")
    if os.path.isdir(p):
        os.rename(p, os.path.join(d, "_Prefabs_disabled_on_server")); print("Prefabs renamed")

if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(sys.argv[1])
