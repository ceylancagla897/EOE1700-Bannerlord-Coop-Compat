# Research dump (11.12.2026)

Source of truth for humans/AI remains **`../HANDOFF.md`** (§11–12). This folder holds raw scan output.

| File / folder | What it is |
|---|---|
| `bannerlord_map.txt` | Install root + top engine DLLs + module size table |
| `modules_detail.txt` | Per-module SubModule parse attempt + stray nested folders |
| `coop-pin-sha256.txt` | SHA-256 of Coop / Coop.Core / GameInterface / Missions (0.1.8 = kit) |
| `coop-decompiled/` | ILSpy type lists + selected `.cs` decompiles |
| `coop-decompiled/types/MAPHIT_*.cs` | DedicatedServer.Core types touching MapScene / Load |
| `coop-decompiled/types/ServerProcessManager.cs` | In-game host spawns second `Bannerlord.exe` |
| `coop-decompiled/types/GI_CoopLoadUI.cs` | `IsSandboxSave` StoryMode filter |

**Tooling on this PC:** `C:\Users\Acer\Downloads\ilspycmd-extract\tools\net8.0\any\ilspycmd.dll`  
Run with kit runtime:  
`...\BannerlordCoop-DedicatedServer-Win64-v0.1.8\engine\dotnet\dotnet.exe exec ilspycmd.dll --disable-updatecheck ...`  
GUI unzip: `C:\Users\Acer\Downloads\ILSpy\ILSpy.exe` (needs Desktop runtime).

**Rule:** never modify Co-op DLLs; only read / decompile.