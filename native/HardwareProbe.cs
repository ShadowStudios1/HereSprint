using System.Runtime.InteropServices;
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
        int context = prefs.Context > 0 ? Math.Clamp(prefs.Context, 512, 32768) :
            prefs.Performance switch { "eco" => 1024, "quality" => Math.Max(4096, fit.Context), _ => fit.Context };
        bool performance = prefs.Performance == "performance";
        if (performance && prefs.Context == 0 && fit.Tier is "hybrid" or "tight")
            context = 1024;
        int threads = prefs.Performance == "eco" ? Math.Max(1, hw.Threads / 2) : hw.Threads;
        var choices = new List<RuntimePlan>();
        foreach (var (backend, devices) in new[] { ("cuda", hw.Cuda), ("vulkan", hw.Vulkan) })
        {
            if (prefs.Backend != "auto" && prefs.Backend != backend) continue;
            var devicesBySpeed = devices.OrderBy(IsShared).ThenByDescending(device => device.Free).ToArray();
            var manual = prefs.Devices.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var selected = manual.Length > 0 ? devicesBySpeed.Where(device => manual.Contains(device.Id)).ToArray() : [];
            if (selected.Length == 0 && devicesBySpeed.Length > 0) selected = [devicesBySpeed[0]];
            if (selected.Length == 0) continue;
            var ids = string.Join(',', selected.Select(device => device.Id));
            bool discrete = selected.All(device => !IsShared(device));
            int reserve = discrete ? (performance ? 384 : 576) : 850;
            int batch = fit.Tier == "excellent" && performance ? 512 : 256;
            if (performance && discrete && prefs.PromptLookup)
                choices.Add(new(backend, ids, context, threads, batch, false, reserve, true));
            choices.Add(new(backend, ids, context, threads, batch, false, reserve));
            choices.Add(new(backend, ids, Math.Min(context, 1024), threads, 128, true, 1200));
        }
        var cpu = new RuntimePlan("cpu", "none", context, threads, 256, false);
        var cpuSafe = new RuntimePlan("cpu", "none", Math.Min(context, 1024), threads, 64, true);
        if (prefs.Backend == "auto" && prefs.Performance is "balanced" or "eco" &&
            model.Bytes <= 950 * MiB && hw.Free > model.Bytes + 1250 * MiB)
            choices.InsertRange(0, [cpu, cpuSafe]);
        else
            choices.AddRange([cpu, cpuSafe]);
        return [.. choices.Distinct()];
    }
}
