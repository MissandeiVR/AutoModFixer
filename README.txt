# AutoModFixer 1.0
[![CodeQL](https://github.com/MissandeiVR/AutoModFixer/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/MissandeiVR/AutoModFixer/actions/workflows/github-code-scanning/codeql)

A universal **BepInEx 5 Preloader Patcher** for Unity Mono games that scans installed plugins, detects renamed or outdated game methods after game updates, and patches them **in memory** at runtime without modifying original mod `.dll` files on disk.

---

## Tested & Verified
- **ATLYSS (`12026.a3`):**
  - Stripped unused `MelonLoader` classes from hybrid dual-loader plugins (`Lilly's Beyond Limits`) to prevent `ReflectionTypeLoadException` warnings.
  - Auto-detected and patched renamed `Player` methods (`Handle_ServerConditions` -> `Handle_ServerParameters`) in RAM at runtime.

---

## Features
- **Non-Destructive In-Memory Patching:** Uses `Mono.Cecil` and `Harmony` to rewrite broken `[HarmonyPatch]` target names and string constants in RAM on launch, leaving original plugin files completely untouched.
- **Universal Unity Mono Support:** Works dynamically across BepInEx 5 Unity Mono games (*ATLYSS*, *Lethal Company*, *Valheim*, *Risk of Rain 2*, etc.) with zero hardcoded game paths.
- **Dual-Loader Cleanup:** Automatically strips unused `MelonLoader` classes from hybrid `.dll` plugins when MelonLoader is not installed.
- **Editable Python & JSON Rule Engine:** Customize fuzzy matching logic in `automodfixer.py` or add manual `"OldName": "NewName"` rules directly inside `fixes.json` without recompiling C#.
- **Safe Error Handling:** Wraps assembly inspection in `try / catch` blocks so unfixable mods are skipped cleanly with a console warning instead of crashing BepInEx or Unity.

---

## Installation
1. Download **`AutoModFixer-v1.0.0.zip`** from the [Releases](../../releases) page.
2. Create a folder inside your game's `BepInEx/patchers/` directory:
   ```text
   <GameFolder>/BepInEx/patchers/AutoModFixer/
   ```
3. Extract both **`AutoModFixer.dll`** and **`automodfixer.py`** into that folder.

---

## How It Works
1. **Scan (`AutoModFixer.dll`):** Before any plugins load, `AutoModFixer.dll` scans all `.dll` files in `BepInEx/plugins/` into `scan.json` and exports the game's current `Assembly-CSharp.dll` classes/methods into `game_methods.json`.
2. **Match (`automodfixer.py`):** Compares `scan.json` against `game_methods.json` using fuzzy similarity matching to detect renamed methods and writes the fix mappings to `fixes.json`.
3. **Patch in RAM (`AutoModFixer.dll`):** Intercepts plugin assembly loading via Harmony and applies all rules in `fixes.json` in memory.

### Windows vs. Linux / SteamOS (Proton)
- **Windows:** If Python 3 is installed, `AutoModFixer.dll` runs `automodfixer.py` automatically on every game launch.
- **Linux / SteamOS (Proton):** `AutoModFixer.dll` automatically generates `scan.json`, `game_methods.json`, and applies `fixes.json` on every boot. Because Proton isolates Windows processes from running native Linux binaries directly, run `automodfixer.py` once in your terminal whenever you add new mods to refresh `fixes.json`:
  ```bash
  python3 /path/to/Game/BepInEx/patchers/AutoModFixer/automodfixer.py
  ```
- **No Python Installed:** You can still use `AutoModFixer.dll` without Python by placing a pre-generated or manually edited `fixes.json` file in the same folder.

---

## Building from Source
1. Install the [.NET SDK](https://microsoft.com).
2. Update `<GameDir>` in `AutoModFixer.csproj` to point to a Unity game with `BepInEx 5` installed (for `BepInEx.dll`, `0Harmony.dll`, and `Mono.Cecil.dll` references).
3. Run:
   ```bash
   dotnet build
   ```
4. Grab the compiled `AutoModFixer.dll` from `bin/Debug/netstandard2.0/AutoModFixer.dll`.

---

## Limitations
- **Unity Mono Only:** Supports Unity Mono games running **BepInEx 5**. Does not support Unity IL2CPP games (BepInEx 6).
- **Signature & Logic Changes:** Automatically fixes renamed methods, attributes, and string constants, but cannot rewrite mods when a game update completely deletes a system or changes method parameter types.
