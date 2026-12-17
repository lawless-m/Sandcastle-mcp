# Sandcastle MCP

Let Claude (or any MCP client) play [Sandcastle](https://store.steampowered.com/app/3216520/) by Bubblebird Studio: dig moats, turn out towers, trace walls, rake the sand, send waves, and watch the sea take it all back.

![A ruined castle with "Claude" written in the sand](docs/signed.jpg)

*Built, flooded and signed by `examples/castle_show.py`, using only the player's tools.*

![The same beach after one last ten-second wave](docs/after-the-wave.jpg)

*Then one last ten-second wave: the castle has become a dune, five flags still stand, and the signature is almost gone.*

It has two parts:

- **Sandcastle Bridge** (`plugin/`): a BepInEx 6 plugin that runs inside the game and serves a small HTTP API on `127.0.0.1:7777`.
- **MCP server** (`mcp/sandcastle_mcp.py`): a dependency-free Python stdio server that exposes the bridge to Claude as tools, plus screenshots of the game window.

This is an unofficial fan project. It is not affiliated with Bubblebird Studio and contains no game files. You need your own copy of the game.

## Fair play

The bridge drives the game's own player controls and builds nothing a player couldn't:

- **Tools:** a tool is taken the way the toolbar takes it.
- **Strokes:** press, hold, glide, release, frame by frame, at screen positions that must be on screen.
- **Options:** set through the tool's own options panel (its sliders, shape buttons, tick and cross).
- **Waves:** the wave button is pressed and held.

Two exceptions:

- `paint` (direct terrain painting) and the game's console (`stamp` and others) are god-mode. They're useful for experiments, but they aren't playing.
- While the bridge drives, it tells the game that its window has focus and that the pointer isn't over the UI. Your keyboard focus may be in another window, and your real mouse may be resting on a button.

## Compatibility

- **Full game (Steam app 3216520):** built and tested, Windows build under Proton, on Linux.
- **Demo (app 4894830):** built and tested. The example castle (shovel, towers, walls, crenellations), the rake, the wave and the save all work. Build against the demo with `-p:GameDir=<demo folder>`. Use only the tools your toolbar offers; the bridge does not unlock anything.
- **Native Linux build:** BepInEx's Linux IL2CPP support crashed on start (`Class::Init signatures have been exhausted`), so run the Windows build through Proton.

## Setup

1. **Use the Windows build.** In Steam, open Sandcastle → Properties → Compatibility, and force **Proton Experimental**. Steam then downloads the Windows build.
2. **Install BepInEx 6 bleeding edge for IL2CPP, win-x64** (tested with build 793). Unzip it into the game folder, next to `Sandcastle.exe`.
3. **Set the launch option** in Properties → General → Launch Options:
   ```
   WINEDLLOVERRIDES="winhttp=n,b" %command%
   ```
4. **Fix the unstripped Unity libraries.** In `BepInEx/config/BepInEx.cfg`, set
   ```
   UnityBaseLibrariesSource =
   ```
   leave it empty, and delete everything in `BepInEx/unity-libs`. Otherwise Il2CppInterop adds duplicate `<>O` types to `UnityEngine.CoreModule`, and loading fails with `Could not load file or assembly UnityEngine.CoreModule`.
5. **Run the game once** so BepInEx generates its interop assemblies (`BepInEx/interop`). Then quit.
6. **Build the plugin** (.NET SDK 6 or later):
   ```
   cd plugin
   dotnet build -c Release            # or -p:GameDir=/path/to/Sandcastle
   ```
   `GameDir` defaults to `~/.steam/steam/steamapps/common/Sandcastle`. The build copies `SandcastleBridge.dll` into `BepInEx/plugins`.
7. **Start the game.** `BepInEx/LogOutput.log` should show `Sandcastle Bridge listening on http://127.0.0.1:7777/`.
8. **Register the MCP server.** `.mcp.json` does this for Claude Code when it runs from this folder. Screenshots need X11 with `xdotool` and ImageMagick.

## MCP tools

| Tool | What it does |
|---|---|
| `sandcastle_state` | Game phase, play time, beach bounds. |
| `sandcastle_screenshot` | What the player sees. |
| `sandcastle_heightmap` | A grid of sand and water heights, as ASCII maps. |
| `sandcastle_tool` | Take a tool: `ShovelMedium`, `RakeMedium`, `TowerRound`, `WallSimple`, `CrenelationSimple`, … |
| `sandcastle_stroke` | Use the held tool: hover, press and hold, glide through `[x, z]` points, rest, release. |
| `sandcastle_toolbox` | The held tool's options panel: list it, set a slider, pick a shape, press `confirm` or `cancel`. |
| `sandcastle_tower` | Place the held tower turned to an exact bucket angle, watching the bucket while sweeping round. |
| `sandcastle_wave` | Hold the wave button for `hold` seconds. Longer holds add more water. |
| `sandcastle_save` | Save the beach as `<name>.save`, next to the player's saves. |
| `sandcastle_console` | The game's console (god-mode). |
| `sandcastle_paint` | Paint terrain directly (god-mode). |

Beach coordinates are world `x, z`: the origin is the middle of the beach, `x` runs towards the sea and `z` along the shore. The default beach is 30 × 15.

## How each tool is used

These techniques were recorded from a human player and copied:

- **Shovel:** a short press, a quick flick to where the sand should go, a short rest while the blade catches up, then release. The press itself scoops. For example: `hold 0.05, speed 8, endhold 0.3`.
- **Round tower:** pick a shape on the panel (`radio`: −1 random, 0–4), set `transform_scale` (0.75–1.5) and `vegetation`. Then press and hold still for about 1.3 s, long enough for the bucket to tip over. Towers stack. The tower rotates like a spoke: while the button is held, the bucket turns by the angle the pointer sweeps round the placing point. Press on the spot, step out to a rim, then travel round the circle (`examples/spin_tower.py x z degrees`). The bucket keeps whatever angle it drifted to while being carried, so a still placement lands at an arbitrary angle. `sandcastle_tower` (`/tower?x=&z=&angle=`) aims exactly: it creeps round the circle while watching the bucket's angle and releases on target. On shape 1 (spiral stairs), the foot of the stairs at bucket angle 0 is about 30° clockwise from facing the camera.
- **Wall / crenellation:** trace the line while holding, release, set `transform_width` and `transform_height` (0.1–1; crenellations also have `transform_length`, the spacing), then press `confirm`.
- **Rake:** hold and drag. Strokes along the shore cut deep grooves; strokes towards or away from the sea barely mark the sand.
- **Waves:** a 1 s hold makes a small wave; a 3 s hold floods the beach.
- **Finger:** press the panel's `drop_tool_hint` button to empty your hand. A stroke with no tool then draws a groove with a finger, about 1 cm deep.

## Examples

`examples/castle_show.py` is the whole show, played through the MCP server as Claude would: a small MCP client that starts `mcp/sandcastle_mcp.py` and calls its tools. It digs a moat and mound, builds towers, walls and crenellations, crowns the corners with stairs towers turned a quarter apart, saves, floods the beach three times, then drops the tool and writes "Claude" in the sand with a finger. Screenshots of each stage go to `examples/out/`. Start it on a beach:

```
python3 examples/castle_show.py
```

The other scripts call the bridge's HTTP API directly:

```
tools/restart_game.sh            # restart the game and open the first save (needs one save)
examples/build_castle.sh         # moat and mound, 4 towers, walls, crenellations, upper towers, save
python3 examples/siege.py        # waves until the flags fall
python3 examples/spin_tower.py -1.5 3 90 1 # a stairs tower (shape 1) turned by sweeping a quarter circle
```

## HTTP API

Every endpoint is a GET and returns JSON:

- **Game:** `/state`, `/saves`, `/load?i=`, `/play`, `/save?name=`.
- **Reading the beach:** `/heightmap?n=`, `/items`, `/project?x=&z=`, `/controls`.
- **Playing:** `/tool?type=&x=&z=`, `/tower?x=&z=&angle=`, `/stroke?pts=x,z;x,z&hold=&speed=&hover=&endhold=`, `/toolbox?label=&value=`, `/wave?hold=`.
- **Recording and god-mode:** `/record?action=start|stop` (logs the player's tool use frame by frame), `/paint`, `/console?cmd=`.

`/new` is incomplete: it stalls at the menu.

## Notes for modders

- **Stroke and panel internals:** a held tool gets `OnAction(Started)` on press, `OnActive` every frame while `PlayerControls.actionPhase` is `Performing`, and `OnAction(Cancelled, duration)` on release. A real click also puts the tool in `PlayerControls.actionnable`. If that's empty, `PlayerControls.Update` also paints with the bare hand along the pointer's path.
- **Focus:** `Game.HasFocus()` (window focus) gates `OnActive`.
- **Over UI:** `Game.OverUi()` makes the game ignore the beach while the pointer is over the UI.
- **Decompiling:** Cpp2IL's `--output-as isil` was enough to read method logic.
