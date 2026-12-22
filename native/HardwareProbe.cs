using System.Runtime.InteropServices;
using System.Buffers;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace HereSprint;

internal sealed class HardwareProbe(string modelPath)
{
    public const long MiB = 1024 * 1024;
    public const long GiB = 1024 * MiB;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo
    {
        public uint Length, Load;
        public ulong Total, Available, PageFile, FreePageFile, Virtual, FreeVirtual, Extended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryInfo status);

    private static (long Total, long Available) Memory()
    {
        var status = new MemoryInfo { Length = (uint)Marshal.SizeOf<MemoryInfo>() };
        return GlobalMemoryStatusEx(ref status) ? ((long)status.Total, (long)status.Available) : (0, 0);
    }

    public static long DiskAvailable(string path) => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;

    internal static (double IntegerMillionPerSecond, double CopyMiBPerSecond) BenchmarkSystem()
    {
        // Warm the same workload before measuring it, then keep the recurring sample small.
        uint seed = IntegerWork(1);
        var watch = Stopwatch.StartNew();
        seed = IntegerWork(seed);
        double rate = 0.5 / watch.Elapsed.TotalSeconds;
        const int size = 8 * (int)MiB;
        var source = ArrayPool<byte>.Shared.Rent(size);
        var destination = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            source.AsSpan(0, size).Fill((byte)seed);
            Buffer.BlockCopy(source, 0, destination, 0, size);
            watch.Restart();
            for (int pass = 0; pass < 4; pass++) Buffer.BlockCopy(source, 0, destination, 0, size);
            return (rate, 32 / watch.Elapsed.TotalSeconds);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(source);
            ArrayPool<byte>.Shared.Return(destination);
        }
    }

    private static uint IntegerWork(uint value)
    {
        for (int i = 0; i < 500_000; i++) value = unchecked(value * 1664525u + 1013904223u);
        return value;
    }

    public async Task<Hardware> ReadAsync(CancellationToken token = default)
    {
        var vulkan = ProbeDevices("vulkan", token);
        var cuda = ProbeDevices("cuda", token);
        await Task.WhenAll(vulkan, cuda);
        var memory = Memory();
        using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        var cpu = cpuKey?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "Windows PC";
        var logical = Environment.ProcessorCount;
        var threads = Math.Clamp((logical + 1) / 2, 1, 12);
        return new Hardware(cpu, logical, threads, memory.Total, memory.Available, DiskAvailable(modelPath),
            await vulkan, await cuda, DisplayNames());
    }

    private static string[] DisplayNames()
    {
        using var cards = Registry.LocalMachine.OpenSubKey(
            @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        if (cards is null) return [];
        var names = new HashSet<string>();
        foreach (string id in cards.GetSubKeyNames())
        {
            if (id.Length != 4 || !id.All(char.IsDigit)) continue;
            try
            {
                using var card = cards.OpenSubKey(id, writable: false);
                if (card?.GetValue("DriverDesc") is string name && name.Length > 0 && !name.Contains("Microsoft Basic"))
                    names.Add(name);
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }
        return [.. names];
    }

    private static async Task<Device[]> ProbeDevices(string backend, CancellationToken cancel)
    {
        var exe = Inference.Exe(backend);
        if (!File.Exists(exe)) return [];
        try
        {
            using var process = Inference.CreateProcess(exe, ["--list-devices"]);
            process.Start();
            ChildProcesses.Attach(process);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                var readOut = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var readErr = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return Regex.Matches(await readOut + "\n" + await readErr,
                    @"(?m)^\s*((?:Vulkan|CUDA)\d+)\s*:\s*(.+?)\s*\((\d+)\s*MiB,\s*(\d+)\s*MiB free\)")
                    .Select(match => new Device(match.Groups[1].Value, match.Groups[2].Value,
                        long.Parse(match.Groups[3].Value) * MiB, long.Parse(match.Groups[4].Value) * MiB)).ToArray();
            }
            finally { Inference.Stop(process); }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return []; }
        catch (System.ComponentModel.Win32Exception) { return []; }
    }

    public static Fit Estimate(ModelFile model, Hardware hw, bool isInstalled = false)
    {
        var best = hw.Cuda.Concat(hw.Vulkan)
            .Where(device => !IsShared(device))
            .Select(device => device.Free)
            .DefaultIfEmpty(0).Max();
        long headroom = Math.Max(0, best - 850 * MiB);
        long ram = (long)(Math.Max(0, model.Bytes - headroom) * 1.13) + 850 * MiB;
        if (!isInstalled && hw.DiskFree < model.Bytes + GiB)
            return new("blocked", "Free up storage to install this model.", 1024, ram);
        if (ram + 650 * MiB > hw.Free)
            return hw.Total > ram + 3 * GiB
                ? new("tight", "Fits more easily with other apps closed. Start with a shorter conversation window.", 1024, ram)
                : new("blocked", "This model needs more memory. Choose a smaller download.", 1024, ram);
        if (headroom >= model.Bytes + 330 * MiB)
            return new("excellent", "The weights should fit in available graphics memory.", 4096, ram);
        if (headroom > 768 * MiB)
            return new("hybrid", "Uses graphics memory and system memory together.", 2048, ram);
        return new("cpu", model.Bytes < 950 * MiB ? "A small model suited to CPU chat." : "Runs on the CPU. Expect slower replies.", 2048, ram);
    }

    public static bool IsShared(Device device) =>
        (device.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase) &&
        !device.Name.Contains("Arc A", StringComparison.OrdinalIgnoreCase) && !device.Name.Contains("Arc B", StringComparison.OrdinalIgnoreCase)) ||
        device.Name.Contains("Graphics", StringComparison.OrdinalIgnoreCase) && !device.Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase);

    public static RuntimePlan[] Plans(Hardware hw, ModelFile model, Preferences prefs)
    {
        var fit = Estimate(model, hw, true);
        int context = prefs.Context > 0 ? Math.Clamp(prefs.Context, 512, Preferences.MaxContextTokens) :
            prefs.Performance switch { "eco" => 1024, "quality" => Math.Max(4096, fit.Context), _ => fit.Context };
        bool performance = prefs.Performance == "performance";
        if (performance && prefs.Context == 0 && fit.Tier is "hybrid" or "tight")
            context = 1024;
        if (prefs.Context == 0)
        {
            long graphics = hw.Cuda.Concat(hw.Vulkan).Where(device => !IsShared(device))
                .Select(device => Math.Max(0, device.Free - GiB)).DefaultIfEmpty().Max();
            long spare = Math.Max(0, hw.Free + graphics - model.Bytes - GiB);
            int extra = spare switch
            {
                >= 64 * GiB => 131072,
                >= 32 * GiB => 65536,
                >= 16 * GiB => 32768,
                >= 8 * GiB => 16384,
                >= 4 * GiB => 8192,
                _ => context
            };
            if (prefs.MaxTokens == 0 && prefs.Performance != "eco") context = Math.Max(context, extra);
            if (prefs.MaxTokens > context / 2)
                context = Math.Max(context, Math.Min(Preferences.MaxContextTokens, prefs.MaxTokens + 2048));
        }
        int safeContext = prefs.Context == 0 ? Math.Min(context, 1024) : context;
        int threads = prefs.Performance switch
        {
            "eco" => Math.Max(1, hw.Threads / 2),
            "performance" => Math.Clamp(hw.Logical - 2, hw.Threads, Math.Max(hw.Threads, 24)),
            _ => hw.Threads
        };
        int cpuBatch = prefs.Performance switch { "eco" => 96, "performance" => 384, _ => 256 };
        var choices = new List<RuntimePlan>();
        foreach (var (backend, devices) in new[] { ("cuda", hw.Cuda), ("vulkan", hw.Vulkan) })
        {
            if (prefs.Backend != "auto" && prefs.Backend != backend) continue;
            var devicesBySpeed = devices.OrderBy(IsShared).ThenByDescending(device => device.Free).ToArray();
            var manual = prefs.Devices.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var selected = manual.Length > 0 ? devicesBySpeed.Where(device => manual.Contains(device.Id)).ToArray() : [];
            if (manual.Length > 0 && selected.Length != manual.Length) continue;
            if (selected.Length == 0 && devicesBySpeed.Length > 0) selected = [devicesBySpeed[0]];
            if (selected.Length == 0) continue;
            var ids = string.Join(',', selected.Select(device => device.Id));
            bool discrete = selected.All(device => !IsShared(device));
            int reserve = prefs.Performance == "eco" ? 1100 : discrete ? (performance ? 384 : 576) : 850;
            int batch = performance ? 512 : cpuBatch;
            if (performance && discrete && prefs.PromptLookup)
                choices.Add(new(backend, ids, context, threads, batch, false, reserve, true));
            choices.Add(new(backend, ids, context, threads, batch, false, reserve));
            if (prefs.Context == 0 && context >= 8192)
                choices.Add(new(backend, ids, Math.Max(4096, context / 2), threads, 128, true, 950));
            choices.Add(new(backend, ids, safeContext, threads, 128, true, 1200));
        }
        if (prefs.Backend is not ("auto" or "cpu") || prefs.Devices.Length > 0)
            return [.. choices.Distinct()];
        var cpu = new RuntimePlan("cpu", "none", context, threads, cpuBatch, false);
        var cpuSafe = new RuntimePlan("cpu", "none", safeContext, threads, 64, true);
        if (prefs.Backend == "auto" && prefs.Performance is "balanced" or "eco" &&
            model.Bytes <= 950 * MiB && hw.Free > model.Bytes + 1250 * MiB)
            choices.InsertRange(0, [cpu, cpuSafe]);
        else
            choices.AddRange([cpu, cpuSafe]);
        return [.. choices.Distinct()];
    }

    public static (string Mode, string Reason) RecommendProfile(Hardware hw)
    {
        long dedicated = hw.Cuda.Concat(hw.Vulkan).Where(device => !IsShared(device))
            .Select(device => device.Free).DefaultIfEmpty().Max();
        if (dedicated >= 4 * GiB && hw.Free >= 5 * GiB)
            return ("performance", "A discrete GPU and available RAM leave room for larger batches and more offloading.");
        if (hw.Total <= 8 * GiB && dedicated < 2 * GiB)
            return ("eco", "Keep more memory and CPU time available for other apps on this PC.");
        return ("balanced", "Use the available graphics and CPU resources with headroom for other apps.");
    }
}
