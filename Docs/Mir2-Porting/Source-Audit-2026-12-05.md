# Mir2 legacy integration — source audit (2026-12-05)

Target project: `we309608566/LyoCrystal`  
Integration base: `phase1/minimal-sim-server`  
Working branch: `integration/mir2-legacy-wil-reader`

Reference source: `lzxsz/MIR2`, `GameOfMir/MirClient`.

## Verified source facts

### WIL/WIX

The reference `WIL.pas` uses `TWMImages`; its binary records are declared in `wmUtil.pas`.

- `TWMImageHeader`: Delphi short string (41 bytes) followed by 32-bit `ImageCount`, `ColorCount`, `PaletteSize`, and `VerFlag`. With the source's 32-bit Delphi record layout, the current header is 60 bytes; the legacy form is 56 bytes.
- `TWMIndexHeader`: short string plus 32-bit `IndexCount` and `VerFlag`; current/legacy sizes are 52/48 bytes.
- `TWMImageInfo`: four 16-bit fields (`nWidth`, `nHeight`, `px`, `py`) plus a 32-bit pointer field. The source reads 8 or 12 bytes depending on its legacy-header branch.
- WIX contains DWORD frame positions. The runtime source reads the position array; it does not use a per-frame size field from WIX.
- The source reads 256 `TRGBQuad` palette entries (1024 bytes), not a 768-byte RGB triplet array. Entries are Windows B,G,R,reserved layout.
- The cached DirectDraw path reads DWORD-aligned 8-bit rows and copies rows in reverse order. Other source paths read packed width×height bytes. The reader therefore exposes the row-layout choice instead of assuming one universal layout.
- The inspected `WIL.pas` path reads indexed pixel bytes directly; it does not run the generic RLE pseudocode from the supplied overview.

The new `LegacyMir2WilReader.cs` is an isolated stream/path reader for this source-derived WIL/WIX variant. It is not yet wired into scene library registries or converted to Crystal `.Lib` files. Real 10th Anniversary files must be tested before declaring compatibility.

### MAP

The reference `MapUnit.pas` declares:

- `TMapHeader`: 52-byte header with Word width/height, title, date and reserved bytes.
- `TMapInfo`: 12 bytes per cell: three Word image values, then door index/offset, animation frame/tick, area and light.
- `LOGICALMAPUNIT = 40`; `UNITX = 48`; `UNITY = 32`.
- `CanMove` checks bit 15 of both background and foreground image values. If the door-index high bit is set, door-offset bit 7 determines whether the door blocks movement.

LyoCrystal's existing `MapReader.LoadMapType0` already recognizes the old 52-byte header and 12-byte cell records. It previously masked the door-index high bit and did not retain the two collision bits as separate state. The current branch now retains `BackBlocked`, `FrontBlocked`, `HasDoor`, `DoorOpen`, and a derived `IsWalkable` property for this old-school map path.

The current LyoCrystal reader still loads the map byte array and creates a full `CellInfo[,]`; it is not yet the original client's moving 3×3 logical-region cache. That performance/streaming change remains a separate integration task.

### Actor timing and direction

The reference `Grobal2.pas` confirms direction values:

| Value | Direction |
|---:|---|
| 0 | Up |
| 1 | Up-right |
| 2 | Right |
| 3 | Down-right |
| 4 | Down |
| 5 | Down-left |
| 6 | Left |
| 7 | Up-left |

The reference `Actor.pas` defines per-action records with start frame, frame count, skipped frames, frame time and movement tick. For the inspected human action table, idle is 4 frames at 200 ms; walk is 6 frames at 90 ms; run is 6 frames at 120 ms. Monster action tables vary. Do not replace these tables with one universal 8-direction loop.

### Existing LyoCrystal resource boundary

The Android shared project compiles `MirGraphics/**/*.cs`. Its existing `MLibrary` reads Crystal's `.Lib` container (`LibVersion = 3`), not original WIL/WIX files. `MImage` metadata and compressed RGBA payload are a separate format, with optional mask data.

Therefore the integration must preserve the existing `.Lib` path and add a deliberate legacy-WIL compatibility bridge. Do not rename WIL files to `.Lib` or feed WIL bytes directly to `MLibrary`.

## Current code changes

- Added `Client_MonoGame.Shared/MirGraphics/LegacyMir2WilReader.cs`.
  - Reads source-derived WIL/WIX headers, index positions, palette and indexed frames.
  - Probes the paired 56-byte WIL / 48-byte WIX and 60-byte WIL / 52-byte WIX layouts; validates counts, palette bounds, index-table length, frame offsets, dimensions and payload bounds before selecting a layout.
  - Rejects pairs where both layouts remain structurally plausible instead of silently guessing. This is a deliberate robustness improvement over the Delphi source's `VerFlag == 0` test, because offset 56 is palette data in the legacy layout and can coincidentally be zero.
  - Supports packed or DWORD-aligned rows and explicit row reversal.
  - Produces RGBA buffers; it does not create GPU textures off the render thread.
- Updated `Client_MonoGame.Shared/MirObjects/MapCode.cs`.
  - Preserves the classic background/foreground collision bits and door state for old-school MAP cells.

## Not yet verified

- The user's actual 10th Anniversary WIL/WIX/MAP files have not been mounted in this execution environment, so binary compatibility is not yet proven.
- No Android build or emulator run has been performed for this branch. The execution container has no `dotnet` SDK, and the GitHub commit lookup has not reported a push-triggered workflow run.
- No claim is made that the new reader is already used by character, map or animation rendering.

## Next integration steps

1. Add synthetic binary fixtures for both WIL header variants and WIX index variants; test frame dimensions, palette conversion, transparency and row orientation.
2. Test against actual 10th Anniversary WIL/WIX files and compare selected frames with a trusted desktop viewer.
3. Build the WIL-to-runtime bridge without breaking Crystal `.Lib` consumers; create GPU textures only on the MonoGame graphics thread.
4. Complete MAP collision integration so movement previews and the local simulation use the same source-derived cell flags and door state.
5. Import the human/monster action tables and connect movement ticks to the existing Android joystick/network-simulation path.
6. Run Android build, then verify real screenshots and continuous movement on a device. APK compilation alone is not acceptance.
