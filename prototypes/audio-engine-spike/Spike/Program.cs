// PROTOTYPE (audio engine spike) - throwaway, never merged.
//
//   Spike list                         list output devices
//   Spike gen <dir>                    generate synthetic gapless/crossfade test tracks (needs ffmpeg on PATH or next to Spike)
//   Spike play [opts] <files...>       play a queue
//     --crossfade <ms>   crossfade instead of gapless
//     --exclusive        exclusive output (WASAPI exclusive; on macOS: hog mode + nominal rate).
//                        macOS: needs an explicit --device, and only built-in / USB devices are touched
//                        (never HDMI, DisplayPort, Bluetooth, virtual...). Rates the device does not list are
//                        never requested. Changes are undone on exit, signals, crashes and the next start.
//     --no-track-rate    exclusive at the device's default format (stock miniaudio), not the track's rate
//     --device <i>       output device index (default: OS default)
//     --period <ms>      device period (default 10)
//     --gc-stress        hammer the managed heap with forced gen-2 collections while playing
//     --auto             no keyboard; print a report at the end
//     --switch-at <s>    (auto) switch to the next device at <s> seconds
//     --skip-at <s>      (auto) skip the current track at <s> seconds
//   Keys while playing: n next | d next device | g toggle GC stress | q quit
using System.Diagnostics;
using FFmpeg.AutoGen;
using Spike;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var argList = args.ToList();
if (argList.Count == 0) { Console.WriteLine("usage: Spike list | gen <dir> | play [opts] <files...>"); return 1; }

ffmpeg.RootPath = Environment.GetEnvironmentVariable("KITARA_FFMPEG")
    ?? (OperatingSystem.IsMacOS() ? (Directory.Exists("/opt/homebrew/lib") ? "/opt/homebrew/lib" : "/usr/local/lib") : AppContext.BaseDirectory);

ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
switch (argList[0])
{
    case "list":
    {
        using var p = new Player(new());
        int n = Native.ka_device_count(p.E);
        Console.WriteLine($"backend: {Native.Stats(p.E).Backend}");
        for (int i = 0; i < n; i++)
        {
            var (name, def) = Native.DeviceName(p.E, i);
            string safe = "";
            if (OperatingSystem.IsMacOS()) safe = Native.MacDeviceSafe(p.E, i, out var tr) ? $"  [{tr}: --exclusive allowed]" : $"  [{tr}: shared only]";
            Console.WriteLine($"  [{i}] {name}{(def ? "  (default)" : "")}{safe}");
        }
        return 0;
    }
    case "gen": return Gen.Run(argList.Count > 1 ? argList[1] : "testaudio");
    case "play": break;
    default: Console.WriteLine("unknown command"); return 1;
}

var files = new List<string>();
bool auto = false, gcStress = false; double switchAt = -1, skipAt = -1;
var player0 = (crossfade: 0, exclusive: false, trackRate: true, device: -1, period: 10u);
for (int i = 1; i < argList.Count; i++)
{
    switch (argList[i])
    {
        case "--crossfade": player0.crossfade = int.Parse(argList[++i]); break;
        case "--exclusive": player0.exclusive = true; break;
        case "--no-track-rate": player0.trackRate = false; break;
        case "--device": player0.device = int.Parse(argList[++i]); break;
        case "--period": player0.period = uint.Parse(argList[++i]); break;
        case "--gc-stress": gcStress = true; break;
        case "--auto": auto = true; break;
        case "--switch-at": switchAt = double.Parse(argList[++i]); break;
        case "--skip-at": skipAt = double.Parse(argList[++i]); break;
        default: files.Add(argList[i]); break;
    }
}

using var player = new Player(files)
{
    CrossfadeMs = player0.crossfade, Exclusive = player0.exclusive, PreferTrackRate = player0.trackRate, PeriodMs = player0.period,
};
int deviceCount = Native.ka_device_count(player.E);

// macOS safety net first: undo what a previously killed run left behind, and make sure that everything this run
// changes is put back on every exit path (normal end, exceptions, SIGINT/SIGTERM/SIGHUP/SIGQUIT).
var signalRegistrations = new List<System.Runtime.InteropServices.PosixSignalRegistration>();
if (OperatingSystem.IsMacOS())
{
    Native.ka_mac_recover(player.E);
    AppDomain.CurrentDomain.ProcessExit += (_, _) => Native.ka_mac_restore(0);
    AppDomain.CurrentDomain.UnhandledException += (_, _) => Native.ka_mac_restore(0);
    foreach (var sig in new[] { System.Runtime.InteropServices.PosixSignal.SIGINT, System.Runtime.InteropServices.PosixSignal.SIGTERM,
                                System.Runtime.InteropServices.PosixSignal.SIGHUP, System.Runtime.InteropServices.PosixSignal.SIGQUIT })
        signalRegistrations.Add(System.Runtime.InteropServices.PosixSignalRegistration.Create(sig, ctx => { ctx.Cancel = true; Native.ka_mac_restore(0); Environment.Exit(130); }));
}

// macOS exclusive = Kitara takes hog mode and sets the nominal rate itself; miniaudio just opens the device.
// Only on an explicitly chosen built-in / USB device, only at a rate the device lists; anything else stays shared.
if (player.Exclusive && OperatingSystem.IsMacOS())
{
    player.Exclusive = false; // miniaudio has no hog mode; shared open (on a device we own, if we got it)
    string transport = "";
    if (player0.device < 0)
        player.Say("macOS --exclusive REFUSED: pass --device <n> (see `Spike list`); the system default device is never modified. Playing shared.");
    else if (!Native.MacDeviceSafe(player.E, player0.device, out transport))
        player.Say($"macOS --exclusive REFUSED: device is {transport}; only built-in/USB devices may be hogged or re-rated. Playing shared, device untouched.");
    else
    {
        int pid = Native.ka_mac_hog(player.E, player0.device, 1);
        if (pid != Environment.ProcessId)
            player.Say($"macOS hog mode not taken (code/owner {pid}); device left as is. Playing shared.");
        else
        {
            player.Say($"macOS hog mode: owner pid now {pid} (this process {Environment.ProcessId}), device is {transport}");
            using var probe = new Decoder(files[0], 48000);
            if (Native.ka_mac_rate_supported(player.E, player0.device, probe.SourceRate) == 1)
            {
                double before = Native.ka_mac_get_rate(player.E, player0.device);
                double r = Native.ka_mac_set_rate(player.E, player0.device, probe.SourceRate);
                player.Say($"macOS nominal rate {before} -> requested {probe.SourceRate}, device reports {r} (original is restored on exit)");
            }
            else
                player.Say($"macOS device does not list {probe.SourceRate} Hz; its rate is left alone and Kitara resamples");
        }
    }
}

// Shared mode opens at the device's own rate (0) so Kitara resamples with soxr, not miniaudio.
// Exclusive mode opens at the first track's rate.
uint firstRate = 0;
if (player.Exclusive && player.PreferTrackRate) { using var d = new Decoder(files[0], 48000); firstRate = (uint)d.SourceRate; }
if (player.OpenDevice(player0.device, firstRate) != 0 && player.Exclusive)
{
    player.Say("exclusive open failed; falling back to shared");
    player.Exclusive = false;
    if (player.OpenDevice(player0.device, 0) != 0) { Flush(); return 2; }
}

var gcThread = new Thread(() =>
{
    var keep = new List<byte[]>();
    while (true)
    {
        if (gcStress)
        {
            for (int i = 0; i < 200; i++) keep.Add(new byte[64 * 1024]);
            if (keep.Count > 2000) keep.RemoveRange(0, 1000);
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
        Thread.Sleep(20);
    }
}) { IsBackground = true };
gcThread.Start();

player.Start();
var clock = Stopwatch.StartNew();
bool switched = false, skipped = false;
uint maxUnderrunEvents = 0;
var pause0 = GC.GetTotalPauseDuration();
while (!player.Finished)
{
    if (!auto && Console.KeyAvailable)
    {
        switch (Console.ReadKey(true).KeyChar)
        {
            case 'n': player.Skip(); break;
            case 'd':
            {
                // Cycle through real devices only (index -1 "OS default" is one of them, so resolve it first).
                deviceCount = Native.ka_device_count(player.E);
                int cur = player.DeviceIndex;
                if (cur < 0) for (int i = 0; i < deviceCount; i++) if (Native.DeviceName(player.E, i).isDefault) cur = i;
                player.SwitchDevice((Math.Max(cur, 0) + 1) % deviceCount);
                break;
            }
            case 'g': gcStress = !gcStress; player.Say($"GC stress {(gcStress ? "ON" : "off")}"); break;
            case 'q': goto done;
        }
    }
    if (auto && switchAt >= 0 && !switched && clock.Elapsed.TotalSeconds >= switchAt)
    {
        switched = true;
        int next = deviceCount < 2 ? player.DeviceIndex : (Math.Max(player.DeviceIndex, 0) + 1) % deviceCount;
        player.SwitchDevice(next);
    }
    if (auto && skipAt >= 0 && !skipped && clock.Elapsed.TotalSeconds >= skipAt) { skipped = true; player.Skip(); }

    var s = Native.Stats(player.E);
    if (s.Rerouted == 1) player.Say("OS rerouted / interrupted the stream (device change event)");
    maxUnderrunEvents = s.UnderrunEvents;
    var (track, sec, info) = player.Position();
    Flush();
    if (!auto)
        Console.Write($"\r{s.Backend} {(s.Exclusive == 1 ? "EXCL" : "shared")} {s.DeviceSampleRate}Hz {KaStats.FormatName(s.DeviceFormat)} | " +
                      $"track {track + 1} {sec,6:F2}s | ring {s.RingFill * 1000.0 / Math.Max(1, s.ClientSampleRate),4:F0}ms | " +
                      $"underruns {s.UnderrunEvents} ({s.UnderrunFrames} fr) | GC {(gcStress ? "STRESS" : "idle")}   ");
    Thread.Sleep(100);
}
done:
var fin = Native.Stats(player.E);
Flush();
Console.WriteLine();
Console.WriteLine("==== report ====");
Console.WriteLine($"backend {fin.Backend}, device '{fin.DeviceName}', {(fin.Exclusive == 1 ? "exclusive" : "shared")}, " +
                  $"device {fin.DeviceSampleRate} Hz {KaStats.FormatName(fin.DeviceFormat)}, period {fin.PeriodFrames} x{fin.Periods}");
Console.WriteLine($"frames played {fin.FramesPlayed}, underrun events {fin.UnderrunEvents} ({fin.UnderrunFrames} frames of inserted silence)");
Console.WriteLine($"managed GC pause total during run: {(GC.GetTotalPauseDuration() - pause0).TotalMilliseconds:F0} ms, gen2 collections {GC.CollectionCount(2)}");
if (OperatingSystem.IsMacOS()) Native.ka_mac_restore(0);
return 0;

void Flush()
{
    lock (player.Log)
    {
        foreach (var l in player.Log) { if (!auto) Console.Write("\r" + new string(' ', 140) + "\r"); Console.WriteLine(l); }
        player.Log.Clear();
    }
}

static class Gen
{
    // Continuous tones split at exact sample positions, so any gap, overlap or padding shows up
    // as a click (audible) and as a jump in the join report (measured).
    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        string ff = File.Exists(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"))
            ? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg") : "ffmpeg";
        foreach (int rate in new[] { 44100, 48000 })
        {
            int seg = rate * 3; // 3 s per track
            string src = $"sine=frequency=440:sample_rate={rate}:duration=9[l];sine=frequency=660:sample_rate={rate}:duration=9[r];[l][r]join=inputs=2:channel_layout=stereo,volume=0.4";
            for (int k = 0; k < 3; k++)
            {
                string trim = $"{src},atrim=start_sample={k * seg}:end_sample={(k + 1) * seg},asetpts=PTS-STARTPTS";
                foreach (var (ext, codec) in new[] { ("flac", "-c:a flac"), ("mp3", "-c:a libmp3lame -b:a 192k"), ("m4a", "-c:a aac -b:a 192k"), ("opus", "-c:a libopus -b:a 128k") })
                {
                    if (ext == "opus" && rate == 44100) continue; // opus is always 48 kHz internally
                    string outFile = Path.Combine(dir, $"tone{rate / 1000}k-{k + 1}.{ext}");
                    Run(ff, $"-y -hide_banner -loglevel error -filter_complex \"{trim}\" {codec} \"{outFile}\"");
                }
            }
        }
        // Crossfade material: two different, clearly distinguishable tracks.
        Run(ff, $"-y -hide_banner -loglevel error -f lavfi -i \"sine=frequency=330:sample_rate=48000:duration=6\" -ac 2 -af volume=0.4 -c:a flac \"{Path.Combine(dir, "xfade-a-330hz.flac")}\"");
        Run(ff, $"-y -hide_banner -loglevel error -f lavfi -i \"sine=frequency=880:sample_rate=48000:duration=6\" -ac 2 -af volume=0.4 -c:a flac \"{Path.Combine(dir, "xfade-b-880hz.flac")}\"");
        // High-rate track for the exclusive-at-track-rate check.
        Run(ff, $"-y -hide_banner -loglevel error -f lavfi -i \"sine=frequency=440:sample_rate=96000:duration=5\" -ac 2 -af volume=0.4 -sample_fmt s32 -c:a flac \"{Path.Combine(dir, "hires-96k.flac")}\"");
        Console.WriteLine($"generated into {Path.GetFullPath(dir)}: each tone set is one continuous 9 s tone split into three 3 s tracks");
        return 0;
    }

    static void Run(string exe, string a)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, a) { UseShellExecute = false })!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception($"ffmpeg failed: {a}");
    }
}
