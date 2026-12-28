using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MyPWAs;

/// <summary>What an app has done since the counting started. Kept only on this computer.</summary>
sealed class Lifetime
{
    public int Opens { get; set; }
    /// <summary>Seconds running, and of those, with the window open.</summary>
    public double On { get; set; }
    public double Seen { get; set; }
    public int Notifications { get; set; }
    public int Songs { get; set; }
    public int Crashes { get; set; }
}

/// <summary>Counts what each app does over time. Costs a tick every half minute.</summary>
static class Lifetimes
{
    sealed class Book { public DateTime Since { get; set; } = DateTime.Now; public Dictionary<string, Lifetime> Apps { get; set; } = []; }

    static Book book = new();
    static bool changed;
    static string File_ => Path.Combine(Store.Dir, "stats.json");
    public static DateTime Since => book.Since;

    public static void Load()
    {
        try { if (File.Exists(File_)) book = JsonSerializer.Deserialize<Book>(File.ReadAllText(File_)) ?? new(); }
        catch (Exception e) when (e is JsonException or IOException) { Log.Write("estatísticas: " + e.Message); }
    }

    public static Lifetime Of(string id) { if (!book.Apps.TryGetValue(id, out var l)) book.Apps[id] = l = new(); return l; }
    public static void Count(string id, Action<Lifetime> what) { what(Of(id)); changed = true; }
    public static void Forget(string id) => changed |= book.Apps.Remove(id);

    public static void Save()
    {
        if (!changed) return;
        try
        {
            File.WriteAllText(File_ + ".tmp", JsonSerializer.Serialize(book));
            File.Move(File_ + ".tmp", File_, true);
            changed = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("estatísticas: " + e.Message); }
    }
}

/// <summary>One process, as Task Manager would show it.</summary>
record Reading(int Pid, string Kind, string Owner, long Memory, double Cpu, double CpuSeconds, int Threads, int Handles);

/// <summary>Reads the engine's processes and says which app each belongs to. Only runs while someone is looking.</summary>
sealed class Meter
{
    readonly Dictionary<int, (DateTime Started, TimeSpan Cpu)> before = [];
    readonly Dictionary<string, (long Bytes, long At)> disk = [];
    long last;
    /// <summary>Processor use is a difference between two readings, so the first after a pause says nothing.</summary>
    public bool Stale => last == 0 || Stopwatch.GetElapsedTime(last).TotalSeconds > 5;

    /// <param name="frames">The top frame of each window, and the app it shows.</param>
    public async Task<List<Reading>> Read(Dictionary<uint, string> frames)
    {
        var env = await Browser.Get();
        var found = new Dictionary<int, (string Kind, string Owner)> { [Environment.ProcessId] = ("MyPWAs", "") };
        foreach (var p in await env.GetProcessExtendedInfosAsync())
        {
            var owner = "";
            foreach (var f in p.AssociatedFrameInfos)
            {
                var top = f;
                while (top.ParentFrameInfo is { } parent) top = parent;
                if (frames.TryGetValue(top.FrameId, out var id)) { owner = id; if (id != "") break; }
            }
            found[p.ProcessInfo.ProcessId] = (p.ProcessInfo.Kind.ToString(), owner);
        }
        return await Task.Run(() => Measure(found));
    }

    List<Reading> Measure(Dictionary<int, (string Kind, string Owner)> found)
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = last == 0 ? 0 : Stopwatch.GetElapsedTime(last, now).TotalSeconds;
        last = now;
        var list = new List<Reading>();
        foreach (var p in Process.GetProcesses()) // one snapshot of them all is cheaper than one each
            using (p)
            {
                if (!found.TryGetValue(p.Id, out var what)) continue;
                try
                {
                    var (cpu, started) = (p.TotalProcessorTime, p.StartTime);
                    // Windows reuses the numbers of processes that ended.
                    var used = seconds > 0 && before.TryGetValue(p.Id, out var b) && b.Started == started ? (cpu - b.Cpu).TotalSeconds / seconds / Environment.ProcessorCount * 100 : 0;
                    before[p.Id] = (started, cpu);
                    list.Add(new Reading(p.Id, what.Kind, what.Owner, Memory(p), Math.Clamp(used, 0, 100), cpu.TotalSeconds, p.Threads.Count, p.HandleCount));
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { } // it ended meanwhile
            }
        foreach (var gone in before.Keys.Except(found.Keys).ToList()) before.Remove(gone);
        return list;
    }

    /// <summary>Bytes an app keeps on disk. Measured at most once a minute.</summary>
    public Task<Dictionary<string, long>> Disk(List<string> ids) => Task.Run(() =>
    {
        lock (disk)
            return ids.ToDictionary(id => id, id =>
            {
                if (disk.TryGetValue(id, out var d) && Environment.TickCount64 - d.At < 60_000) return d.Bytes;
                var folder = new DirectoryInfo(Path.Combine(Store.Dir, "webview", "EBWebView", "WV2Profile_" + id));
                long bytes = 0;
                try { if (folder.Exists) bytes = folder.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Sum(Length); }
                catch (IOException) { }
                disk[id] = (bytes, Environment.TickCount64);
                return bytes;
            });
    });

    static long Length(FileInfo f) { try { return f.Length; } catch (IOException) { return 0; } }

    /// <summary>The memory only this process uses, the figure Task Manager shows.</summary>
    static long Memory(Process p)
    {
        var m = new Counters { Size = (uint)Marshal.SizeOf<Counters>() };
        return K32GetProcessMemoryInfo(p.Handle, ref m, m.Size) && m.PrivateWorkingSet > 0 ? (long)m.PrivateWorkingSet : p.WorkingSet64; // older Windows 11 lacks it
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Counters
    {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile, Private, PrivateWorkingSet;
        public ulong SharedCommit;
    }
    [DllImport("kernel32.dll")] static extern bool K32GetProcessMemoryInfo(IntPtr process, ref Counters counters, uint size);
}
