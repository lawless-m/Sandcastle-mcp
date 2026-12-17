using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace SandcastleBridge;

[BepInPlugin("claude.sandcastle.bridge", "Sandcastle Bridge", "0.12.8")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource L;

    public override void Load()
    {
        L = Log;
        AddComponent<MainThread>();
        var harmony = new HarmonyLib.Harmony("claude.sandcastle.bridge");
        harmony.PatchAll(typeof(Hands));
        harmony.PatchAll(typeof(ToolSpy));
        AnyToolSpy.Patch(harmony);
        harmony.PatchAll(typeof(ToolboxWatch));
        harmony.PatchAll(typeof(OverUiWhileDriving));
        harmony.PatchAll(typeof(FocusWhileDriving));
        new Thread(HttpBridge.Serve) { IsBackground = true, Name = "SandcastleBridge.Http" }.Start();
        L.LogInfo($"Sandcastle Bridge listening on http://127.0.0.1:{HttpBridge.Port}/");
    }
}

// Runs queued work on Unity's main thread: the game and its simulation are not thread-safe.
public class MainThread : MonoBehaviour
{
    static readonly ConcurrentQueue<(Func<string> work, TaskCompletionSource<string> done)> Queue = new();

    public static Task<string> Run(Func<string> work)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Enqueue((work, tcs));
        return tcs.Task;
    }

    void Update()
    {
        while (Queue.TryDequeue(out var item))
        {
            try { item.done.SetResult(item.work()); }
            catch (Exception e) { item.done.SetException(e); }
        }
        Recorder.Tick();
        Api.WaveTick();
    }
}

// Records each frame where the player's pointer state changes, to learn how real clicks and drags drive the tools.
static class Recorder
{
    public static bool On;
    static readonly System.Collections.Generic.List<string> Lines = new();
    static string last = "";
    static Vector2 lastPointer;

    public static void Start() { Lines.Clear(); last = ""; On = true; }
    public static void Note(string line) { if (On && Lines.Count < 3000) Lines.Add(line); }

    public static string Stop()
    {
        On = false;
        return Json.Obj(("frames", Lines.Count.ToString()), ("log", Json.Str(string.Join("\n", Lines))));
    }

    public static void Tick()
    {
        if (!On || Lines.Count > 3000) return;
        var game = Game.Instance;
        var pc = game != null ? game.playerControls : null;
        if (pc == null) return;
        var item = pc.ActiveItem;
        var state = $"act={pc.actionPhase} sec={pc.secondaryActionPhase} drag={pc.dragPhase} sdrag={pc.secondaryDragPhase} " +
                    $"pan={pc.panPhase} orbit={pc.orbitPhase} mod={pc.modifierPhase} item={(item != null ? item.GetIl2CppType().Name : "-")}";
        var moved = (pc.pointerPosition - lastPointer).magnitude > 25f;
        if (state == last && !moved) return;
        last = state;
        lastPointer = pc.pointerPosition;
        Lines.Add($"f{Time.frameCount} t={Time.unscaledTime:F2} ptr={pc.pointerPosition} cur={pc.cursorPosition} {state}");
    }
}

// Minimal HTTP/1.0 server over a raw socket (HttpListener needs http.sys, which Wine only partly provides).
static class HttpBridge
{
    public const int Port = 7777;

    public static void Serve()
    {
        var listener = new TcpListener(IPAddress.Loopback, Port);
        listener.Start();
        while (true)
        {
            var client = listener.AcceptTcpClient();
            Task.Run(() => Handle(client));
        }
    }

    static async Task Handle(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        var buf = new byte[8192];
        var n = await stream.ReadAsync(buf, 0, buf.Length);
        var requestLine = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0];
        var target = requestLine.Split(' ').Length > 1 ? requestLine.Split(' ')[1] : "/";

        int status = 200;
        string body;
        try
        {
            body = await MainThread.Run(() => Api.Dispatch(target));
        }
        catch (Exception e)
        {
            status = 500;
            body = Json.Obj(("error", Json.Str(e.GetType().Name + ": " + e.Message)));
        }

        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.0 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        var headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes, 0, headBytes.Length);
        await stream.WriteAsync(bytes, 0, bytes.Length);
    }
}

static class Api
{
    public static string Dispatch(string target)
    {
        var parts = target.Split('?', 2);
        var q = new Query(parts.Length > 1 ? parts[1] : "");
        return parts[0] switch
        {
            "/state" => State(),
            "/heightmap" => Heightmap(q),
            "/paint" => Paint(q),
            "/console" => ConsoleCommand(q),
            "/record" => q.Str("action", "start") == "stop" ? Recorder.Stop() : StartRecording(),
            "/controls" => Controls(),
            "/items" => Items(),
            "/project" => Project(q),
            "/saves" => Saves(),
            "/load" => LoadSave(q),
            "/new" => NewBeach(),
            "/play" => PlayBeach(),
            "/save" => SaveBeach(q),
            "/wave" => Wave(q),
            "/tool" => SelectTool(q),
            "/toolbox" => ToolboxWatch.Use(q),
            "/tower" => PlaceTower(q),
            "/stroke" => Stroke(q),
            "/hover" => Hover(q),
            "/camera" => CameraShot(q),
            _ => throw new ArgumentException($"unknown path {parts[0]}; try /state, /heightmap?n=32, /paint?op=Add&x=0&z=0&sx=1&sy=0.2&sz=1")
        };
    }

    static global::Console console;

    // The player's saved beaches, as the game lists them.
    static string Saves()
    {
        var files = Game.Instance.GetSavefiles();
        var sb = new StringBuilder("[");
        for (int i = 0; i < files.Length; i++) sb.Append(i > 0 ? "," : "").Append(Json.Str(files[i]));
        return Json.Obj(("saves", sb.Append(']').ToString()));
    }

    // Opens a saved beach: by index into /saves (default 0), or by path.
    static string LoadSave(Query q)
    {
        var files = Game.Instance.GetSavefiles();
        var path = q.Str("path", "");
        if (path.Length == 0)
        {
            if (files.Length == 0) throw new InvalidOperationException("no saved beaches");
            path = files[Math.Clamp(q.Int("i", 0), 0, files.Length - 1)];
        }
        Game.Instance.Load(path);
        return Json.Obj(("loading", Json.Str(path)));
    }

    // Starts a new beach with the game's current configuration (the last layout, format, sand and waves chosen).
    static string NewBeach()
    {
        var game = Game.Instance;
        if (game.configuration == null) throw new InvalidOperationException("the game has no configuration yet");
        game.New(game.configuration);
        return Json.Obj(("starting", "true"));
    }

    // Switches a loaded beach from Stop to play mode (HUD and toolbar), as the menu does after loading.
    static string PlayBeach()
    {
        Game.Instance.Play();
        return Json.Obj(("phase", Json.Str(Game.Instance.phase.ToString())));
    }

    // Saves the beach as the game's own save does, next to the player's saves.
    static string SaveBeach(Query q)
    {
        var name = q.Str("name", "Claude");
        foreach (var ch in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        var path = System.IO.Path.Combine(Application.persistentDataPath, name + ".save");
        Game.Instance.Save(path);
        return Json.Obj(("saved", Json.Str(path)));
    }

    // The wave button: pressing starts a wave, holding builds it, releasing sends it.
    static float waveEnd = -1;

    static string Wave(Query q)
    {
        var water = Game.Instance.beach.water;
        if (waveEnd >= 0) throw new InvalidOperationException("a wave is already being built");
        var hold = Mathf.Clamp(q.Float("hold", 1f), 0.05f, 10f);
        water.StartCustomWave();
        waveEnd = Time.unscaledTime + hold;
        return Json.Obj(("hold", Json.Num(hold)));
    }

    public static void WaveTick()
    {
        if (waveEnd < 0 || Time.unscaledTime < waveEnd) return;
        waveEnd = -1;
        Game.Instance.beach.water.EndCustomWave();
    }

    // Places the held tower turned so its bucket reads `angle` degrees, watching the bucket as a player would.
    static string PlaceTower(Query q)
    {
        var x = q.Float("x", 0); var z = q.Float("z", 0);
        var sp = Camera.main.WorldToScreenPoint(Game.Instance.beach.SnapOnSurface(new Vector3(x, 0, z)));
        if (sp.z <= 0 || sp.x < 0 || sp.y < 0 || sp.x > Screen.width || sp.y > Screen.height)
            throw new ArgumentException($"point {x},{z} is off screen; move the camera first");
        var secs = Hands.QueueAimed(new Vector2(x, z), q.Float("angle", 0), q.Float("radius", 0.8f), q.Float("hover", 0.4f));
        return Json.Obj(("maxSeconds", Json.Num(secs)));
    }

    // Takes a tool the way the toolbar does: reuse the tool of that type if it exists (there is one per type),
    // otherwise create it on the sand at (x, z); then Item.SetActive(), which wakes the tool and puts it in hand.
    static string SelectTool(Query q)
    {
        var type = Enum.Parse<Item.Type>(q.Str("type", "ShovelMedium"), true);
        var game = Game.Instance;
        Item tool = null;
        foreach (var it in game.items)
            if (it != null && it.GetIl2CppType().Name == type.ToString()) { tool = it; break; }
        var created = false;
        if (tool == null)
        {
            var at = RequireBeach().SnapOnSurface(new Vector3(q.Float("x", 0), 0, q.Float("z", 0)));
            tool = Item.Create(Item.GetPrefab(type), at, Quaternion.identity);
            created = true;
        }
        if (!tool.IsActive) tool.SetActive();
        return Json.Obj(("tool", Json.Str(tool.name)), ("created", Json.Bool(created)), ("active", Json.Bool(tool.IsActive)),
                        ("pos", Json.Vec(tool.transform.position)));
    }

    // Queues a press along a path of beach points; the game's PlayerControls then works the held tool.
    static string Stroke(Query q)
    {
        RequireBeach();
        var pts = new System.Collections.Generic.List<Vector2>();
        foreach (var pair in q.Str("pts", "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var xz = pair.Split(',');
            pts.Add(new Vector2(float.Parse(xz[0], CultureInfo.InvariantCulture), float.Parse(xz[1], CultureInfo.InvariantCulture)));
        }
        if (pts.Count == 0) throw new ArgumentException("pts is required: x1,z1;x2,z2;...");
        // A hand can only point at what is on screen.
        var beach = Game.Instance.beach;
        foreach (var pt in pts)
        {
            var sp = Camera.main.WorldToScreenPoint(beach.SnapOnSurface(new Vector3(pt.x, 0, pt.y)));
            if (sp.z <= 0 || sp.x < 0 || sp.y < 0 || sp.x > Screen.width || sp.y > Screen.height)
                throw new ArgumentException($"point {pt.x},{pt.y} is off screen ({sp.x:F0},{sp.y:F0}); move the camera first");
        }
        Hands.CallOnPoint = q.Int("onpoint", 0) == 1;
        Hands.SetPhase = q.Int("phase", 1) == 1;
        var seconds = Hands.Queue(pts, q.Float("speed", 8f), q.Float("hover", 0.3f), q.Float("hold", 0.15f), q.Float("endhold", 0.1f), q.Str("button", "primary") == "secondary");
        return Json.Obj(("queued", pts.Count.ToString()), ("seconds", Json.Num(seconds)), ("pending", Json.Num(Hands.PendingSeconds)));
    }

    // Moves the pointer to a beach point without pressing, carrying whatever is held; the hand then rests there.
    static string Hover(Query q)
    {
        var beach = RequireBeach();
        var xz = new Vector2(q.Float("x", 0), q.Float("z", 0));
        var sp = Camera.main.WorldToScreenPoint(beach.SnapOnSurface(new Vector3(xz.x, 0, xz.y)));
        if (sp.z <= 0 || sp.x < 0 || sp.y < 0 || sp.x > Screen.width || sp.y > Screen.height)
            throw new ArgumentException($"point {xz.x},{xz.y} is off screen ({sp.x:F0},{sp.y:F0}); move the camera first");
        var seconds = Hands.QueueHover(xz, q.Float("seconds", 0.6f));
        return Json.Obj(("seconds", Json.Num(seconds)), ("pending", Json.Num(Hands.PendingSeconds)));
    }

    // The camera rig: a pivot on the beach, turned to look at it, and a zoom. With any of x, y, z, rx, ry, rz or
    // zoom given, cuts to that shot (the others stay as they are), as the game does when it loads a beach.
    static string CameraShot(Query q)
    {
        var rig = Game.Instance.cameraRig;
        var t = rig.transform;
        var p = t.position; var r = t.eulerAngles; var z = rig.GetZoom();
        string[] keys = { "x", "y", "z", "rx", "ry", "rz", "zoom" };
        if (Array.Exists(keys, k => q.Has(k)))
        {
            p = new Vector3(q.Float("x", p.x), q.Float("y", p.y), q.Float("z", p.z));
            r = new Vector3(q.Float("rx", r.x), q.Float("ry", r.y), q.Float("rz", r.z));
            rig.Set(p, Quaternion.Euler(r), q.Float("zoom", z));
        }
        return Json.Obj(("pivot", Json.Vec(t.position)), ("rotation", Json.Vec(t.eulerAngles)), ("zoom", Json.Num(rig.GetZoom())),
                        ("orbit", Json.Vec(rig.orbit.localEulerAngles)), ("camera", Json.Vec(rig.cam.transform.position)),
                        ("cameraRotation", Json.Vec(rig.cam.transform.eulerAngles)));
    }

    static string StartRecording() { Recorder.Start(); return Json.Obj(("recording", "true")); }

    static string Controls()
    {
        var pc = Game.Instance.playerControls;
        var item = pc.ActiveItem;
        return Json.Obj(("pointer", $"[{Json.Num(pc.pointerPosition.x)},{Json.Num(pc.pointerPosition.y)}]"),
                        ("cursor", Json.Vec(pc.cursorPosition)),
                        ("action", Json.Str(pc.actionPhase.ToString())), ("drag", Json.Str(pc.dragPhase.ToString())),
                        ("secondaryAction", Json.Str(pc.secondaryActionPhase.ToString())),
                        ("activeItem", Json.Str(item != null ? item.GetIl2CppType().Name : "")),
                        ("draggable", Json.Str(pc.draggable != null ? pc.draggable.GetIl2CppType().Name : "")),
                        ("dragDistance", Json.Num(pc.dragDistance)),
                        ("screen", $"[{Screen.width},{Screen.height}]"),
                        ("driving", Hands.Driving ? "true" : "false"), ("aimError", Json.Num(Hands.LastAimError)), ("placeError", Json.Str(Hands.LastPlaceError)));
    }

    // Every item on the beach: tools, moulds, toys and findables, with where they lie.
    static string Items()
    {
        var sb = new StringBuilder("[");
        foreach (var it in Game.Instance.items)
        {
            if (it == null) continue;
            if (sb.Length > 1) sb.Append(',');
            sb.Append(Json.Obj(("type", Json.Str(it.GetIl2CppType().Name)), ("name", Json.Str(it.name)),
                               ("pos", Json.Vec(it.transform.position)), ("active", Json.Bool(it.IsActive))));
        }
        return Json.Obj(("items", sb.Append(']').ToString()));
    }

    // World point on the sand surface to screen pixels (origin bottom-left, as Unity uses).
    static string Project(Query q)
    {
        var beach = RequireBeach();
        var world = beach.SnapOnSurface(new Vector3(q.Float("x", 0), 0, q.Float("z", 0)));
        var s = Camera.main.WorldToScreenPoint(world);
        return Json.Obj(("world", Json.Vec(world)), ("screen", Json.Vec(s)), ("screenSize", $"[{Screen.width},{Screen.height}]"));
    }

    // Opens the game's own console window if needed, submits one command line, and returns the console's text.
    static string ConsoleCommand(Query q)
    {
        var cmd = q.Str("cmd", "");
        if (cmd.Length == 0) throw new ArgumentException("cmd is required, e.g. /console?cmd=help");
        if (console == null) console = Window.Create<global::Console>();
        console.Submit(cmd);
        var log = console.logText != null ? console.logText.text : "";
        return Json.Obj(("ok", "true"), ("cmd", Json.Str(cmd)), ("log", Json.Str(log)));
    }

    static Beach RequireBeach()
    {
        var game = Game.Instance;
        if (game == null || game.beach == null || game.beach.readback == null)
            throw new InvalidOperationException("no beach loaded");
        return game.beach;
    }

    static string State()
    {
        var game = Game.Instance;
        if (game == null) return Json.Obj(("phase", Json.Str("no game")));
        var fields = new System.Collections.Generic.List<(string, string)>
        {
            ("phase", Json.Str(game.phase.ToString())),
            ("paused", Json.Bool(game.IsPaused)),
            ("playTime", Json.Num(game.playTime)),
            ("timeScale", Json.Num(game.timeScale)),
        };
        if (game.beach != null)
        {
            var b = game.beach.bounds;
            fields.Add(("boundsMin", Json.Vec(b.min)));
            fields.Add(("boundsMax", Json.Vec(b.max)));
        }
        return Json.Obj(fields.ToArray());
    }

    // n x n grid over the beach bounds, row-major from (min.x, min.z); x varies fastest.
    static string Heightmap(Query q)
    {
        var beach = RequireBeach();
        int n = Math.Clamp(q.Int("n", 32), 2, 128);
        var b = beach.bounds;
        var ground = new StringBuilder();
        var water = new StringBuilder();
        for (int j = 0; j < n; j++)
        for (int i = 0; i < n; i++)
        {
            var x = Mathf.Lerp(b.min.x, b.max.x, i / (float)(n - 1));
            var z = Mathf.Lerp(b.min.z, b.max.z, j / (float)(n - 1));
            var cell = beach.readback.Sampler(new Vector3(x, 0, z));
            if (ground.Length > 0) { ground.Append(','); water.Append(','); }
            ground.Append(Json.Num(cell.groundHeight));
            water.Append(Json.Num(cell.waterAmount));
        }
        return Json.Obj(("n", n.ToString()), ("boundsMin", Json.Vec(b.min)), ("boundsMax", Json.Vec(b.max)),
                        ("ground", $"[{ground}]"), ("water", $"[{water}]"));
    }

    // Applies the game's own ground brush. Position and scale are in world units; data fields feed the brush's cell values.
    static string Paint(Query q)
    {
        var beach = RequireBeach();
        var op = Enum.Parse<Brush.Operation>(q.Str("op", "Add"), true);
        var pos = new Vector3(q.Float("x", 0), q.Float("y", 0), q.Float("z", 0));
        var rot = Quaternion.Euler(0, q.Float("yaw", 0), 0);
        var scale = new Vector3(q.Float("sx", 1), q.Float("sy", 0.2f), q.Float("sz", 1));
        var brush = new Brush(op, pos, rot, scale)
        {
            shape = Enum.Parse<Brush.Shape>(q.Str("shape", "Circle"), true),
            easing = Enum.Parse<Brush.Easing>(q.Str("easing", "OutQuad"), true),
        };
        var data = new Ground.GroundCell
        {
            sandAmount = q.Float("sand", 0),
            sediment = q.Float("sediment", 0),
            obstacleHeight = q.Float("obstacle", 0),
            fertility = q.Float("fertility", 0),
        };
        var before = beach.readback.Sampler(pos).groundHeight;
        beach.ground.Paint(brush, data);
        return Json.Obj(("ok", "true"), ("op", Json.Str(op.ToString())), ("groundBefore", Json.Num(before)),
                        ("note", Json.Str("readback updates asynchronously; re-sample after a moment")));
    }
}

// Logs the calls the game makes into the shovel, while the recorder runs, to learn how a real click drives it.
[HarmonyLib.HarmonyPatch]
static class ToolSpy
{
    static void Log(string what, Shovel s, PlayerControls.Context c)
    {
        if (!Recorder.On) return;
        Recorder.Note($"f{Time.frameCount} {what} phase={c.phase} started={c.started} performing={c.performing} performed={c.performed} " +
                      $"ptr={c.pointerPosition} dur={c.duration:F2} holding={s.holding} point={s.point}");
    }

    [HarmonyLib.HarmonyPatch(typeof(Shovel), nameof(Shovel.OnAction))]
    [HarmonyLib.HarmonyPrefix]
    static void OnAction(Shovel __instance, PlayerControls.Context context) => Log("OnAction", __instance, context);

    static string lastActive = "";

    [HarmonyLib.HarmonyPatch(typeof(Shovel), nameof(Shovel.OnActive))]
    [HarmonyLib.HarmonyPrefix]
    static void OnActive(Shovel __instance, PlayerControls.Context context)
    {
        if (!Recorder.On) return;
        var key = $"{context.phase}/{__instance.holding}";
        // Every frame while holding (to compare carries); otherwise only on changes.
        if (key == lastActive && !__instance.holding) return;
        lastActive = key;
        Recorder.Note($"f{Time.frameCount} OnActive phase={context.phase} holding={__instance.holding} ptr={context.pointerPosition} " +
                      $"delta={context.pointerDelta} point={__instance.point} water={__instance.collectedWater:F3} driving={Hands.Driving} " +
                      $"{ControlsNote()}");
    }

    static string ControlsNote()
    {
        var pc = Game.Instance.playerControls;
        var item = pc.ActiveItem;
        return $"active={(item != null ? item.GetIl2CppType().Name : "-")} draggable={(pc.draggable != null ? pc.draggable.GetIl2CppType().Name : "-")} " +
               $"drag={pc.dragPhase} dragDist={pc.dragDistance:F1} actionnable={(pc.actionnable != null ? pc.actionnable.name : "-")}";
    }

}

// Watches the other tool families (moulds such as towers, walls and crenellations, rakes) the way ToolSpy watches the
// shovel, so the player's use of each can be recorded and copied.
static class AnyToolSpy
{
    public static void Patch(HarmonyLib.Harmony harmony)
    {
        foreach (var t in new[] { typeof(Mold), typeof(Wall), typeof(Rake) })
        {
            // OnSecondaryAction is deliberately not hooked: with a hook there, a right-click drag on a held tool
            // crashed the game with no report.
            harmony.Patch(HarmonyLib.AccessTools.Method(t, "OnAction"), prefix: new HarmonyLib.HarmonyMethod(typeof(AnyToolSpy), nameof(Action)));
            harmony.Patch(HarmonyLib.AccessTools.Method(t, "OnActive"), prefix: new HarmonyLib.HarmonyMethod(typeof(AnyToolSpy), nameof(Active)));
        }
    }

    static void Action(Tool __instance, PlayerControls.Context __0, System.Reflection.MethodBase __originalMethod)
    {
        if (!Recorder.On) return;
        Recorder.Note($"f{Time.frameCount} {__instance.GetIl2CppType().Name}.{__originalMethod.Name} phase={__0.phase} ptr={__0.pointerPosition} " +
                      $"delta={__0.pointerDelta} dur={__0.duration:F2} {State(__instance)}");
    }

    static string last = "";

    static void Active(Tool __instance, PlayerControls.Context __0)
    {
        if (!Recorder.On) return;
        var pc = Game.Instance.playerControls;
        var busy = pc.actionPhase != PlayerControls.InteractionPhase.Cancelled || pc.secondaryActionPhase != PlayerControls.InteractionPhase.Cancelled;
        var key = $"{__0.phase}/{pc.actionPhase}/{pc.secondaryActionPhase}/{pc.modifierPhase}";
        if (!busy && key == last) return;   // every frame while a button is down, otherwise only on changes
        last = key;
        Recorder.Note($"f{Time.frameCount} {__instance.GetIl2CppType().Name}.OnActive phase={__0.phase} act={pc.actionPhase} sec={pc.secondaryActionPhase} " +
                      $"mod={pc.modifierPhase} ptr={__0.pointerPosition} delta={__0.pointerDelta} {State(__instance)}");
    }

    static string State(Tool t)
    {
        var tr = t.transform;
        var s = $"pos={tr.position} rot={tr.eulerAngles.y:F0} scale={tr.localScale}";
        var mold = t.TryCast<Mold>();
        if (mold != null) s += $" wet={mold.wet} raze={mold.raze} variation={mold.variation} bucketRot={(mold.mold != null ? mold.mold.eulerAngles.y : float.NaN):F0} stage={mold.stage} bucketPos={(mold.mold != null ? mold.mold.position : Vector3.zero)}";
        var wall = t.TryCast<Wall>();
        if (wall != null) s += $" spacing={wall.spacing:F2} wallScale={wall.scale} crenelation={wall.crenelation}";
        var rake = t.TryCast<Rake>();
        if (rake != null) s += $" radius={rake.radius:F2}";
        return s;
    }
}

// The options panel the game shows for the held tool (tower shape, wall width and height, the tick and cross).
// Each slider, radio and button is noted as the game adds it, so the bridge can work it as a click would.
[HarmonyLib.HarmonyPatch]
static class ToolboxWatch
{
    class Control
    {
        public string Kind = "", Label = "";
        public IntPtr Panel;                       // the Toolbox it belongs to
        public float Min, Max;
        public string[] Options = Array.Empty<string>();
        public Il2CppSystem.Object Ui;             // BSlider, BRadio or BButton, to check it is still on screen
        public Action<float> Set = _ => { };
    }

    static readonly System.Collections.Generic.List<Control> controls = new();

    [HarmonyLib.HarmonyPatch(typeof(Toolbox), nameof(Toolbox.Clear))]
    [HarmonyLib.HarmonyPrefix]
    static void Clear(Toolbox __instance) => controls.RemoveAll(c => c.Panel == __instance.Pointer);   // only that panel's controls

    [HarmonyLib.HarmonyPatch(typeof(Toolbox), nameof(Toolbox.AddSlider))]
    [HarmonyLib.HarmonyPostfix]
    static void Slider(Toolbox __instance, BSlider __result, float minValue, float maxValue, string tooltip, UnityEngine.Events.UnityAction<float> onChange)
    {
        var ui = __result;
        controls.Add(new Control { Panel = __instance.Pointer, Kind = "slider", Label = tooltip, Min = minValue, Max = maxValue, Ui = ui,
            Set = v => { ui.Value = v; onChange?.Invoke(v); } });
    }

    [HarmonyLib.HarmonyPatch(typeof(Toolbox), nameof(Toolbox.AddRadio))]
    [HarmonyLib.HarmonyPostfix]
    static void Radio(Toolbox __instance, BRadio __result, Il2CppSystem.Collections.Generic.List<BRadio.OptionItem> items, UnityEngine.Events.UnityAction<int> onChange)
    {
        var ui = __result;
        var names = new string[items.Count];
        for (int i = 0; i < items.Count; i++) names[i] = $"{items[i].value}:{items[i].name}";
        controls.Add(new Control { Panel = __instance.Pointer, Kind = "radio", Label = "radio", Options = names, Ui = ui,
            Set = v => { ui.Value = (int)v; onChange?.Invoke((int)v); } });
    }

    [HarmonyLib.HarmonyPatch(typeof(Toolbox), nameof(Toolbox.AddButton))]
    [HarmonyLib.HarmonyPostfix]
    static void Button(Toolbox __instance, BButton __result, string tooltip, UnityEngine.Events.UnityAction onClick)
    {
        controls.Add(new Control { Panel = __instance.Pointer, Kind = "button", Label = tooltip, Ui = __result, Set = _ => onClick?.Invoke() });
    }

    // /toolbox lists the controls; /toolbox?label=transform_height&value=0.5 sets a slider; for a radio give the
    // option's value; /toolbox?label=confirm presses a button.
    public static string Use(Query q)
    {
        controls.RemoveAll(c => c.Ui == null || c.Ui.TryCast<Component>() == null || c.Ui.TryCast<Component>().gameObject == null);
        var label = q.Str("label", "");
        if (label.Length > 0)
        {
            var c = controls.FindLast(x => x.Label == label) ?? throw new ArgumentException($"no control '{label}' on the panel");
            var v = q.Float("value", 0f);
            if (c.Kind == "slider") v = Mathf.Clamp(v, c.Min, c.Max);
            c.Set(v);
        }
        var sb = new StringBuilder("[");
        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (i > 0) sb.Append(',');
            sb.Append(Json.Obj(("kind", Json.Str(c.Kind)), ("label", Json.Str(c.Label)),
                ("min", Json.Num(c.Min)), ("max", Json.Num(c.Max)),
                ("value", c.Ui.TryCast<BSlider>() is BSlider bs ? Json.Num(bs.Value) : c.Ui.TryCast<BRadio>() is BRadio br ? br.Value.ToString() : "null"),
                ("options", "[" + string.Join(",", Array.ConvertAll(c.Options, Json.Str)) + "]")));
        }
        return Json.Obj(("controls", sb.Append(']').ToString()));
    }
}

// While the bridge drives, the real mouse may rest on a UI element; the game asks Game.OverUi() and would then
// ignore beach input. (Patching the IsOverUi property had no effect: its getter is compiled inline.)
[HarmonyLib.HarmonyPatch(typeof(Game), nameof(Game.OverUi))]
static class OverUiWhileDriving
{
    static void Postfix(ref bool __result) { if (Hands.Driving) __result = false; }
}

// The game only updates the held tool while its window has focus. When the bridge drives, its hand is on the game
// even if the player's keyboard focus is in another window.
[HarmonyLib.HarmonyPatch(typeof(Game), nameof(Game.HasFocus))]
static class FocusWhileDriving
{
    static void Postfix(ref bool __result) { if (Hands.Driving) __result = true; }
}

// The bridge's hands: while a stroke is running, it overrides the player's pointer and button at the start of
// each PlayerControls.Update, so the game's own input handling drives the held tool.
[HarmonyLib.HarmonyPatch]
static class Hands
{
    class Step
    {
        public Vector2 Xz; public bool Down; public bool Secondary; public float Seconds;
        public bool FollowPrev;          // start where the previous step ended (after an aim step)
        public float MinDown;            // keep the button down at least this long since the press
        public bool Aim; public Vector2 Centre; public float Radius, Target;   // creep round Centre until the bucket reads Target
        public bool Settle;              // hold still until the bucket has glided onto Centre
        public bool Look;                // at the end of this hover, refuse to go on unless the pointer is over Xz
        public bool Park;                // resting after a queue: not driving, ended by the next queue
    }

    static readonly System.Collections.Generic.Queue<Step> Steps = new();
    static Step current;
    static Vector2? stepFrom;
    static Vector2? heldScreen;
    static Vector2 heldXz;
    static float stepLeft;
    static Vector2 lastScreen;
    static int decrementFrame = -1;
    static int deltaFrame = -1;
    public static bool CallOnPoint;
    // Experiment: when false, the button phase is left alone and only the tool's own OnAction calls are made,
    // in case setting actionPhase also runs the game's bare-hand mode (a finger trail in the sand).
    public static bool SetPhase = true;
    static bool inOnPoint;
    static Vector2 frameDelta;
    // After a queue ends the hand rests where it stopped for a moment, as a player's would, rather than letting the
    // tool jump to wherever the real mouse lies; the next queue glides on from there. Resting is not driving.
    public static bool Driving => (current != null && !current.Park) || Steps.Count > 0;

    public static float PendingSeconds
    {
        get { float t = current != null && current.Park ? 0 : stepLeft; foreach (var s in Steps) t += s.Seconds; return t; }
    }

    static void EndRest() { if (current != null && current.Park) stepLeft = 0; }
    static void Rest() => Steps.Enqueue(new Step { Down = false, Seconds = 2f, FollowPrev = true, Park = true });

    public static float Queue(System.Collections.Generic.List<Vector2> pts, float speed, float hover, float hold, float endHold, bool secondary)
    {
        float total = 0;
        void Add(Vector2 xz, bool down, float secs) { Steps.Enqueue(new Step { Xz = xz, Down = down, Secondary = secondary, Seconds = secs }); total += secs; }
        EndRest();
        Add(pts[0], false, hover);                       // move there and let the tool aim
        Add(pts[0], true, hold);                         // press and hold (the shovel scoops while held)
        for (int i = 1; i < pts.Count; i++)              // drag along the path
        {
            var a = pts[i - 1]; var b = pts[i];
            Add(b, true, (b - a).magnitude / speed);  // the pointer glides there frame by frame
        }
        Add(pts[^1], true, endHold);                     // brief hold at the end
        Add(pts[^1], false, 0.1f);                       // release
        Rest();
        return total;
    }

    [HarmonyLib.HarmonyPatch(typeof(PlayerControls), nameof(PlayerControls.Update))]
    [HarmonyLib.HarmonyPrefix]
    static void BeforeUpdate(PlayerControls __instance) => Apply(__instance);

    [HarmonyLib.HarmonyPatch(typeof(PlayerControls), nameof(PlayerControls.SetPointerData))]
    [HarmonyLib.HarmonyPostfix]
    static void AfterSetPointerData(PlayerControls __instance) => Apply(__instance);

    static void Apply(PlayerControls pc)
    {
        if (current == null || stepLeft <= 0)
        {
            if (Steps.Count == 0)
            {
                if (current != null) { pc.actionPhase = PlayerControls.InteractionPhase.Cancelled; pc.secondaryActionPhase = PlayerControls.InteractionPhase.Cancelled; pc.actionnable = null; }
                current = null;
                return;
            }
            var prev = current;
            stepFrom = prev != null ? prev.Xz : (Vector2?)null;
            current = Steps.Dequeue();
            if (current.FollowPrev && prev != null) current.Xz = prev.Xz;
            if (current.MinDown > 0) current.Seconds = Math.Max(current.Seconds, current.MinDown - (Time.unscaledTime - pressTime));
            stepLeft = current.Seconds;
            if (current.Aim && prev != null) { var o = prev.Xz - current.Centre; aimPhi = Mathf.Atan2(o.y, o.x) * (180f / (float)Math.PI); aimSettled = 0; current.Xz = prev.Xz; }
        }
        if (decrementFrame != Time.frameCount)
        {
            stepLeft -= Time.unscaledDeltaTime; decrementFrame = Time.frameCount;
            if (current.Aim) AimStep(pc);
            if (current.Settle) SettleStep(pc);
            if (current.Look) LookStep(pc);
        }

        pc.startedOverUi = false;   // the real mouse may rest on a UI button (see OverUiWhileDriving)

        var beach = Game.Instance.beach;
        // Glide: interpolate from the previous point to this step's point over the step's duration, every frame.
        var t = current.Seconds > 0 ? Mathf.Clamp01(1f - stepLeft / current.Seconds) : 1f;
        var xz = stepFrom.HasValue ? Vector2.Lerp(stepFrom.Value, current.Xz, t) : current.Xz;
        // Like a real mouse: whole pixels, and a fixed screen point while the hand is still (re-aiming at a sinking
        // hole each frame would make the pointer creep).
        Vector2 screen;
        var still = !stepFrom.HasValue || stepFrom.Value == current.Xz;
        if (still && heldScreen.HasValue && heldXz == current.Xz) screen = heldScreen.Value;
        else
        {
            var sp = Camera.main.WorldToScreenPoint(beach.SnapOnSurface(new Vector3(xz.x, 0, xz.y)));
            screen = new Vector2(Mathf.Round(sp.x), Mathf.Round(sp.y));
            if (still) { heldScreen = screen; heldXz = current.Xz; } else heldScreen = null;
        }
        // Delta is worked out once per frame, because Apply runs twice per frame.
        if (deltaFrame != Time.frameCount)
        {
            frameDelta = screen - lastScreen;   // exactly zero when still, as with a real hand (still = the shovel digs)
            lastScreen = screen;
            deltaFrame = Time.frameCount;
        }
        pc.pointerDelta = frameDelta;
        pc.pointerPosition = screen;
        if (CallOnPoint && !inOnPoint)
        {
            // Experiment: fire the game's own pointer-moved handler, as a real mouse event would.
            inOnPoint = true;
            try { pc.OnPoint(new UnityEngine.InputSystem.InputAction.CallbackContext()); }
            finally { inOnPoint = false; }
            pc.pointerDelta = frameDelta;
            pc.pointerPosition = screen;
        }
        // A real press goes Started (first frame), Performing (held), Performed (release frame), then Cancelled.
        // Once per frame (Apply runs twice per frame): mirror what a real click does. The press calls the held
        // tool's OnAction(Started), the hold keeps actionPhase Performing (the game then calls OnActive each frame),
        // and the release calls OnAction(Cancelled) with the held duration.
        if (frameApplied != Time.frameCount)
        {
            frameApplied = Time.frameCount;
            framePhase = current.Down ? PlayerControls.InteractionPhase.Performing : PlayerControls.InteractionPhase.Cancelled;
            if (SetPhase) { if (current.Secondary) pc.secondaryActionPhase = framePhase; else pc.actionPhase = framePhase; }
            var tool = pc.ActiveItem != null ? pc.ActiveItem.TryCast<Tool>() : null;
            if (current.Down && !wasDown)
            {
                pressTime = Time.unscaledTime;
                var ctx = new PlayerControls.Context(screen, frameDelta, PlayerControls.InteractionPhase.Started, 0f);
                if (tool != null) { if (current.Secondary) tool.OnSecondaryAction(ctx); else tool.OnAction(ctx); }
            }
            else if (!current.Down && wasDown)
            {
                var ctx = new PlayerControls.Context(screen, frameDelta, PlayerControls.InteractionPhase.Cancelled, Time.unscaledTime - pressTime);
                if (tool != null) { if (current.Secondary) tool.OnSecondaryAction(ctx); else tool.OnAction(ctx); }
            }
            wasDown = current.Down;
        }
        if (SetPhase) { if (current.Secondary) pc.secondaryActionPhase = framePhase; else pc.actionPhase = framePhase; }
        // A real click on the held tool fills the controls' actionnable slot with the tool's Actionnable. While the
        // button is down and that slot (and draggable) is empty, PlayerControls.Update paints with the bare hand along
        // the pointer's path, so leaving it empty made every carry drag a finger through the sand as well.
        pc.actionnable = current.Down && pc.ActiveItem != null ? pc.ActiveItem.GetComponentInChildren<Actionnable>() : null;
    }

    // Like a player watching the bucket: creep round the circle a little each frame towards the target angle.
    // Sweeping the pointer counter-clockwise (in x,z) lowers the bucket's angle.
    static float aimPhi;
    static int aimSettled;

    static void AimStep(PlayerControls pc)
    {
        var mold = pc.ActiveItem != null ? pc.ActiveItem.TryCast<Mold>() : null;
        if (mold == null || mold.mold == null) { stepLeft = 0; return; }
        var d = Mathf.DeltaAngle(mold.mold.eulerAngles.y, current.Target);   // how far the bucket still has to turn
        if (Mathf.Abs(d) < 1.5f) { if (++aimSettled >= 8) stepLeft = 0; } else aimSettled = 0;
        aimPhi += Mathf.Clamp(-d * 0.15f, -2f, 2f);
        current.Xz = current.Centre + current.Radius * new Vector2(Mathf.Cos(aimPhi * ((float)Math.PI / 180f)), Mathf.Sin(aimPhi * ((float)Math.PI / 180f)));
        stepFrom = current.Xz;
        LastAimError = d;
    }

    public static float LastAimError;
    public static string LastPlaceError = "";

    // The bucket glides to the pressed spot over a few frames; moving on before it arrives drags it off the spot.
    static void SettleStep(PlayerControls pc)
    {
        var mold = pc.ActiveItem != null ? pc.ActiveItem.TryCast<Mold>() : null;
        if (mold == null || mold.mold == null) { stepLeft = 0; return; }
        var p = mold.mold.position;
        var off = (new Vector2(p.x, p.z) - current.Centre).magnitude;
        if (off < 0.02f) stepLeft = 0;
    }

    // Before pressing, look: the sand under the pointer must be the spot itself. With a low camera the pointer's
    // line can meet a tower or the mound first, and the bucket would drop there; a tipped bucket cannot be taken back.
    static void LookStep(PlayerControls pc)
    {
        // The tool trails the pointer with a springy lag, so give it time to arrive; go on as soon as it does.
        var c = pc.cursorPosition;
        var off = (new Vector2(c.x, c.z) - current.Xz).magnitude;
        if (off <= 0.1f) { stepLeft = 0; return; }
        if (stepLeft > Time.unscaledDeltaTime * 1.5f) return;
        LastPlaceError = $"spot hidden from the camera: the pointer meets the sand {off:F2} m away; nothing placed. Move the camera";
        Steps.Clear();
        stepLeft = 0;
    }

    // Place a mould (tower) at xz, turned so its bucket reads `angle`: press, step out to the rim, creep round
    // until the bucket reads the angle, rest, release. The button stays down long enough to tip the bucket.
    public static float QueueHover(Vector2 xz, float seconds)
    {
        EndRest();
        Steps.Enqueue(new Step { Xz = xz, Down = false, Seconds = seconds });
        Rest();
        return seconds;
    }

    public static float QueueAimed(Vector2 xz, float angle, float radius, float hover)
    {
        var rim = xz + new Vector2(radius, 0);
        LastPlaceError = "";
        EndRest();
        Steps.Enqueue(new Step { Xz = xz, Down = false, Seconds = hover });
        Steps.Enqueue(new Step { Xz = xz, Down = false, Seconds = 0.6f, Look = true });
        Steps.Enqueue(new Step { Xz = xz, Down = true, Seconds = 0.1f });
        Steps.Enqueue(new Step { Xz = xz, Down = true, Seconds = 0.8f, Settle = true, Centre = xz });
        Steps.Enqueue(new Step { Xz = rim, Down = true, Seconds = 0.4f });
        Steps.Enqueue(new Step { Down = true, Seconds = 6f, Aim = true, Centre = xz, Radius = radius, Target = angle });
        Steps.Enqueue(new Step { Down = true, Seconds = 0.3f, FollowPrev = true, MinDown = 1.4f });
        Steps.Enqueue(new Step { Down = false, Seconds = 0.1f, FollowPrev = true });
        Rest();
        return hover + 0.6f + 0.1f + 0.8f + 0.4f + 6f + 1.4f + 0.1f;   // an upper bound: aiming usually ends early
    }

    static bool wasDown;
    static float pressTime;
    static int frameApplied = -1;
    static PlayerControls.InteractionPhase framePhase;
}

class Query
{
    readonly System.Collections.Generic.Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);

    public Query(string raw)
    {
        foreach (var pair in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            values[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
        }
    }

    public string Str(string k, string d) => values.TryGetValue(k, out var v) ? v : d;
    public float Float(string k, float d) => values.TryGetValue(k, out var v) ? float.Parse(v, CultureInfo.InvariantCulture) : d;
    public bool Has(string k) => values.ContainsKey(k);
    public int Int(string k, int d) => values.TryGetValue(k, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : d;
}

static class Json
{
    public static string Num(float f) => float.IsFinite(f) ? f.ToString("0.####", CultureInfo.InvariantCulture) : "null";
    public static string Bool(bool b) => b ? "true" : "false";
    public static string Str(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "").Replace("\t", "\\t") + "\"";
    public static string Vec(Vector3 v) => $"[{Num(v.x)},{Num(v.y)},{Num(v.z)}]";
    public static string Obj(params (string key, string value)[] fields)
    {
        var sb = new StringBuilder("{");
        for (int i = 0; i < fields.Length; i++)
            sb.Append(i > 0 ? "," : "").Append(Str(fields[i].key)).Append(':').Append(fields[i].value);
        return sb.Append('}').ToString();
    }
}
