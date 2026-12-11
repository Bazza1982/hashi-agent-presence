using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Hashiko.Presence;

// Values describe the whole machine. Null means unavailable or not yet sampled.
public sealed record ResourceGpu(string Id, string Name, double? Percent, ulong? DedicatedUsed,
    ulong DedicatedTotal, ulong? SharedUsed, ulong SharedTotal);
public sealed record ResourceDisk(string Name, double? Percent, double? Read, double? Write);
public sealed record ResourceNetwork(string Id, string Name, string Kind, double? Receive, double? Send);
public sealed record ResourceSnapshot(long Timestamp, double? Cpu, ulong? RamUsed, ulong? RamTotal,
    ResourceGpu[] Gpus, ResourceDisk[] Disks, ResourceNetwork[] Networks);
public interface ISystemResourceSampler : IDisposable { ResourceSnapshot Sample(); }

/// <summary>Read-only Windows counters; no WMI subprocesses, driver installation or elevation.</summary>
public sealed class SystemResourceSampler : ISystemResourceSampler
{
    private readonly PdhQuery _pdh = new();
    private readonly Dictionary<string, (long Receive, long Send, long Tick)> _network = new();
    private List<Adapter> _adapters = new();
    private long _inventoryAt;
    private (ulong Idle, ulong Kernel, ulong User)? _cpu;
    private bool _disposed;

    public SystemResourceSampler()
    {
        _pdh.Add("cpu", @"\Processor Information(_Total)\% Processor Utility");
        _pdh.Add("gpu", @"\GPU Engine(*)\Utilization Percentage");
        _pdh.Add("vram", @"\GPU Adapter Memory(*)\Dedicated Usage");
        _pdh.Add("shared", @"\GPU Adapter Memory(*)\Shared Usage");
        _pdh.Add("disk-idle", @"\PhysicalDisk(*)\% Idle Time");
        _pdh.Add("disk-read", @"\PhysicalDisk(*)\Disk Read Bytes/sec");
        _pdh.Add("disk-write", @"\PhysicalDisk(*)\Disk Write Bytes/sec");
    }

    public ResourceSnapshot Sample()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var tick = Stopwatch.GetTimestamp();
        var counters = _pdh.Read();
        double? fallback = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var next = (Idle: idle.Value, Kernel: kernel.Value, User: user.Value);
            if (_cpu is { } old && next.Kernel >= old.Kernel && next.User >= old.User && next.Idle >= old.Idle)
            {
                var total = next.Kernel - old.Kernel + next.User - old.User;
                if (total > 0) fallback = Percent(100d * (total - Math.Min(total, next.Idle - old.Idle)) / total);
            }
            _cpu = next;
        }
        var cpu = counters["cpu"].Values.FirstOrDefault();
        cpu = cpu.HasValue ? Percent(cpu.Value) : fallback;
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        bool memoryOk = GlobalMemoryStatusEx(ref memory);
        if (_inventoryAt == 0 || Stopwatch.GetElapsedTime(_inventoryAt, tick).TotalSeconds >= 60)
        {
            _adapters = ReadAdapters(); _inventoryAt = tick;
        }
        var engines = AggregateGpuEngines(counters["gpu"]);
        var gpus = _adapters.Select(a => new ResourceGpu(a.Id, a.Name,
            engines.GetValueOrDefault(a.Id), FindMemory(counters["vram"], a.Id), a.Dedicated,
            FindMemory(counters["shared"], a.Id), a.Shared)).ToArray();
        var disks = counters["disk-idle"].Keys.Union(counters["disk-read"].Keys)
            .Union(counters["disk-write"].Keys).Where(k => k != "_Total").OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => new ResourceDisk(k, counters["disk-idle"].GetValueOrDefault(k) is { } v ? Percent(100 - v) : null,
                Nonnegative(counters["disk-read"].GetValueOrDefault(k)), Nonnegative(counters["disk-write"].GetValueOrDefault(k))))
            .ToArray();
        var networks = new List<ResourceNetwork>();
        var seen = new HashSet<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is not (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or
                        NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT))
                    continue;
                // IP Helper marks physical adapters and NDIS filter interfaces explicitly.
                // Names/descriptions cannot reliably distinguish VPN/QoS/WFP clones.
                if (!IsPhysicalInterface(nic)) continue;
                try
                {
                    var s = nic.GetIPStatistics();
                    double? receive = null, send = null;
                    if (_network.TryGetValue(nic.Id, out var old))
                    {
                        var seconds = Stopwatch.GetElapsedTime(old.Tick, tick).TotalSeconds;
                        receive = Rate(s.BytesReceived, old.Receive, seconds);
                        send = Rate(s.BytesSent, old.Send, seconds);
                    }
                    _network[nic.Id] = (s.BytesReceived, s.BytesSent, tick); seen.Add(nic.Id);
                    networks.Add(new(nic.Id, nic.Name, nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "wifi" : "ethernet",
                        receive, send));
                }
                catch (NetworkInformationException) { }
            }
        }
        catch (NetworkInformationException) { }
        foreach (var id in _network.Keys.Where(k => !seen.Contains(k)).ToArray()) _network.Remove(id);
        return new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), cpu,
            memoryOk ? memory.TotalPhys - Math.Min(memory.AvailPhys, memory.TotalPhys) : null,
            memoryOk ? memory.TotalPhys : null, gpus, disks, networks.ToArray());
    }

    private static bool IsPhysicalInterface(NetworkInterface nic)
    {
        try
        {
            var properties = nic.GetIPProperties();
            int index = nic.Supports(NetworkInterfaceComponent.IPv4) ? properties.GetIPv4Properties()?.Index ?? 0 :
                nic.Supports(NetworkInterfaceComponent.IPv6) ? properties.GetIPv6Properties()?.Index ?? 0 : 0;
            if (index <= 0) return false;
            var row = new InterfaceRow { Index = (uint)index };
            return GetIfEntry2(ref row) == 0 && (row.Flags & 3) == 1;
        }
        catch (NetworkInformationException) { return false; }
    }
    // MIB_IF_ROW2: only InterfaceIndex and InterfaceAndOperStatusFlags are used.
    // The native structure is 1352 bytes on both Win32 and Win64 (8-byte packing).
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    private struct InterfaceRow
    {
        [FieldOffset(8)] public uint Index;
        [FieldOffset(1152)] public byte Flags;
    }
    [DllImport("iphlpapi.dll")] private static extern uint GetIfEntry2(ref InterfaceRow row);

    public static double? Rate(long current, long previous, double seconds) =>
        current >= previous && seconds > 0 && double.IsFinite(seconds) ? (current - previous) / seconds : null;
    private static double? Nonnegative(double? v) => v is >= 0 && double.IsFinite(v.Value) ? v : null;
    private static double Percent(double v) => Math.Clamp(v, 0, 100);
    private static readonly Regex GpuInstance = new(
        @"luid_(0x[0-9a-f]+_0x[0-9a-f]+)_phys_(\d+)(?:_eng_(\d+))?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static string? AdapterId(string instance)
    {
        var m = GpuInstance.Match(instance);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }
    public static Dictionary<string, double?> AggregateGpuEngines(IReadOnlyDictionary<string, double?> counters)
    {
        // Processes share an engine. Sum that engine's processes, then use the busiest engine per adapter (Task Manager convention).
        return counters.Where(p => p.Value is >= 0 && double.IsFinite(p.Value.Value))
            .Select(p => (Match: GpuInstance.Match(p.Key), Value: p.Value!.Value))
            .Where(p => p.Match.Success && p.Match.Groups[3].Success)
            .GroupBy(p => p.Match.Groups[1].Value.ToLowerInvariant())
            .ToDictionary(a => a.Key, a => (double?)Percent(a.GroupBy(p =>
                p.Match.Groups[2].Value + ":" + p.Match.Groups[3].Value).Max(e => e.Sum(p => p.Value))));
    }
    private static ulong? FindMemory(Dictionary<string, double?> counters, string id)
    {
        var values = counters.Where(p => AdapterId(p.Key) == id && p.Value is >= 0).Select(p => p.Value!.Value).ToArray();
        return values.Length == 0 ? null : (ulong)values.Sum();
    }
    public void Dispose() { if (_disposed) return; _disposed = true; _pdh.Dispose(); }

    private sealed record Adapter(string Id, string Name, ulong Dedicated, ulong Shared);
    private static List<Adapter> ReadAdapters()
    {
        var result = new List<Adapter>(); IntPtr factory = IntPtr.Zero;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out factory) != 0) return result;
            var enumerate = Method<EnumAdapter>(factory, 12); // IDXGIFactory1.EnumAdapters1
            for (uint i = 0; i < 32; i++)
            {
                if (enumerate(factory, i, out var adapter) != 0) break;
                try
                {
                    if (Method<GetDescription>(adapter, 10)(adapter, out var d) != 0 || (d.Flags & 2) != 0) continue;
                    var id = $"0x{unchecked((uint)d.Luid.High):x8}_0x{d.Luid.Low:x8}";
                    result.Add(new(id, d.Description.Trim(), (ulong)d.DedicatedVideoMemory, (ulong)d.SharedSystemMemory));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException) { }
        finally { if (factory != IntPtr.Zero) Marshal.Release(factory); }
        return result;
    }
    private static T Method<T>(IntPtr obj, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapter(IntPtr self, uint index, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDescription(IntPtr self, out AdapterDescription description);
    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public Luid Luid; public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low, High; public readonly ulong Value => ((ulong)High << 32) | Low; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);

    private sealed class PdhQuery : IDisposable
    {
        private IntPtr _query;
        private readonly Dictionary<string, IntPtr> _counters = new();
        public PdhQuery() { PdhOpenQuery(null, IntPtr.Zero, out _query); }
        public void Add(string key, string path)
        {
            _counters[key] = _query != IntPtr.Zero && PdhAddEnglishCounter(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;
        }
        public Dictionary<string, Dictionary<string, double?>> Read()
        {
            var ok = _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;
            return _counters.ToDictionary(p => p.Key, p => ok ? Values(p.Value) : new Dictionary<string, double?>());
        }
        private static Dictionary<string, double?> Values(IntPtr counter)
        {
            var result = new Dictionary<string, double?>();
            if (counter == IntPtr.Zero) return result;
            uint bytes = 0, count = 0;
            const uint doubleFormat = 0x200;
            if (PdhGetFormattedCounterArray(counter, doubleFormat, ref bytes, out count, IntPtr.Zero) != 0x800007D2 ||
                bytes == 0 || bytes > 32 * 1024 * 1024) return result;
            var buffer = Marshal.AllocHGlobal((int)bytes);
            try
            {
                if (PdhGetFormattedCounterArray(counter, doubleFormat, ref bytes, out count, buffer) != 0) return result;
                int size = Marshal.SizeOf<CounterItem>();
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(buffer + i * size);
                    var name = Marshal.PtrToStringUni(item.Name);
                    if (name != null) result[name] = item.Value.Status <= 1 && double.IsFinite(item.Value.Number) ? item.Value.Number : null;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return result;
        }
        public void Dispose() { if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; } }
        [StructLayout(LayoutKind.Sequential)] private struct CounterValue { public uint Status; public double Number; }
        [StructLayout(LayoutKind.Sequential)] private struct CounterItem { public IntPtr Name; public CounterValue Value; }
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")]
        private static extern uint PdhOpenQuery(string? source, IntPtr data, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
        private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr data, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
        private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    }
}

/// <summary>A single worker owns native handles; visibility cancels waits and rejects stale deliveries.</summary>
public sealed class SystemResourceSession : IDisposable
{
    private readonly Func<ISystemResourceSampler> _factory;
    private readonly Action<Action> _dispatch;
    private readonly Action<ResourceSnapshot> _publish;
    private CancellationTokenSource? _cancel;
    private Task _worker = Task.CompletedTask;
    private int _generation;
    private bool _disposed;
    public bool Active => _cancel != null;
    public SystemResourceSession(Action<Action> dispatch, Action<ResourceSnapshot> publish, Func<ISystemResourceSampler>? factory = null)
    { _dispatch = dispatch; _publish = publish; _factory = factory ?? (() => new SystemResourceSampler()); }
    public void SetActive(bool active)
    {
        if (_disposed || Active == active) return;
        _generation++;
        _cancel?.Cancel(); _cancel?.Dispose(); _cancel = null;
        if (!active) return;
        var cancel = new CancellationTokenSource(); _cancel = cancel;
        var token = cancel.Token; var generation = _generation; var previous = _worker;
        _worker = Task.Run(async () =>
        {
            try
            {
                await previous.ConfigureAwait(false); token.ThrowIfCancellationRequested();
                using var sampler = _factory();
                while (!token.IsCancellationRequested)
                {
                    ResourceSnapshot sample;
                    try { sample = sampler.Sample(); }
                    catch { sample = new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), null, null, null, [], [], []); }
                    if (token.IsCancellationRequested) break;
                    _dispatch(() => { if (!_disposed && generation == _generation && Active) _publish(sample); });
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch { /* Unsupported counters never take down the player. Next activation retries. */ }
        });
    }
    public void Dispose() { if (_disposed) return; SetActive(false); _disposed = true; }
}
