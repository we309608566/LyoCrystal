# Phase 1 Minimal Simulation Server

This is an isolated TCP protocol simulator for the LyoCrystal client. It references the repository's existing `Shared` project and uses the original packet classes and serialization rather than redefining packet layouts.

## Current scope

- Sends `Connected` after accepting a client.
- Accepts `ClientVersion` and replies with `ClientVersion(Result=1)`.
- Accepts any test login and returns one predefined `SelectInfo`.
- Accepts selection of that character and sends `StartGame(Result=4)`, `MapInformation`, `UserInformation`, and `TimeOfDay`.
- Echoes keep-alive packets.
- Handles turn, walk, and run requests and returns authoritative `UserLocation`.
- Logs packet IDs, packet types, stages, and movement coordinates.

## Client connection

The client defaults to port `7000`. On Android, its runtime configuration file is under the client resource root: `Cache/Mobile/Runtime/Mir2Config.ini` (with the Android resource root set to `/storage/emulated/0/mir2`). Its network address is configured there when `[Network] UseConfig=true` is set:

```ini
[Network]
UseConfig=true
IPAddress=192.168.1.20
Port=7000
```

Replace the example address with the computer running this simulator:
- Android emulator on the same host computer: use `10.0.2.2`.
- Physical Android phone: use the host computer's LAN address; both devices must be reachable on the same network.
- Windows client on the same computer: use `127.0.0.1`.

The simulator listens on all interfaces. Allow TCP port 7000 through the host firewall if connecting from another device.

## Build

From the repository root:

```bash
dotnet build Tools/Phase1SimServer/Phase1SimServer.csproj -c Release
dotnet run --project Tools/Phase1SimServer/Phase1SimServer.csproj -- --port 7000 --map-index 0 --map-file 0 --map-title "测试地图" --x 330 --y 270
```

## Protocol self-test

```bash
dotnet run --project Tools/Phase1SimServer/Phase1SimServer.csproj -- --self-test
```

This round-trips the original Shared packet serializer/parser for the handshake, login, character selection, game start, map information, user information, movement, and keep-alive packets.

## Important test configuration

The defaults target the Bichon main map found in the user's `we309608566/mir2` resource repository: `Map/0.map`, map index `0`, 700×700 cells, spawn `(350,245)`. The inspected file has a 52-byte header followed by 12 bytes per cell and is classified as Type 0. The client appends `.map` to `MapInformation.FileName`, so the protocol value is `0`, not `0.map`. Important parser note: the client Type 0 reader interprets the door index at cell offset +6, while the server Type 0 walkability reader currently checks offset +8. The total record size agrees, but door semantics do not; server-side door/collision handling must be reconciled before we rely on it. The current simulator deliberately does not use that server parser. Confirm that the same `Map/0.map` exists in the Android client resource root before the visual test.

The first movement implementation only advances coordinates by direction and does not yet consult the server-side MAP walkability grid. It is intended to validate client input, packet exchange, and position correction first. Map collision validation is the next implementation step.

The simulator deliberately does not modify the Android client, its resource loading, map rendering, character rendering, animation, or joystick code.
