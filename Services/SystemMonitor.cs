using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using TopBar.Interop;

namespace TopBar.Services;

/// <summary>Samples CPU, memory and network throughput once per call. Call it about once a second.</summary>
internal sealed class SystemMonitor
{
    private const int InterfaceRefreshInterval = 30;

    private ulong _prevIdle, _prevKernel, _prevUser;
    private bool _hasCpuBaseline;

    private NetworkInterface[] _interfaces = Array.Empty<NetworkInterface>();
    private long _prevReceived, _prevSent;
    private long _prevTimestamp;
    private int _samplesSinceRefresh;

    public double CpuPercent { get; private set; }
    public double MemoryPercent { get; private set; }
    public double NetUpBytesPerSecond { get; private set; }
    public double NetDownBytesPerSecond { get; private set; }
    public bool NetworkAvailable { get; private set; }

    public void Sample()
    {
        SampleCpu();
        SampleMemory();
        SampleNetwork();
    }

    private void SampleCpu()
    {
        if (!Win32.GetSystemTimes(out var idle, out var kernel, out var user)) return;

        ulong idleNow = idle.ToUInt64();
        ulong kernelNow = kernel.ToUInt64();
        ulong userNow = user.ToUInt64();

        if (_hasCpuBaseline)
        {
            // Kernel time already contains idle time, so total = kernel + user.
            ulong total = (kernelNow - _prevKernel) + (userNow - _prevUser);
            ulong busy = total - (idleNow - _prevIdle);
            CpuPercent = total == 0 ? 0 : Math.Clamp(busy * 100.0 / total, 0, 100);
        }

        _prevIdle = idleNow;
        _prevKernel = kernelNow;
        _prevUser = userNow;
        _hasCpuBaseline = true;
    }

    private void SampleMemory()
    {
        var status = new Win32.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Win32.MEMORYSTATUSEX>() };
        if (!Win32.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0) return;
        MemoryPercent = (status.ullTotalPhys - status.ullAvailPhys) * 100.0 / status.ullTotalPhys;
    }

    private void SampleNetwork()
    {
        long now = Stopwatch.GetTimestamp();

        if (_interfaces.Length == 0 || _samplesSinceRefresh++ % InterfaceRefreshInterval == 0)
            _interfaces = NetworkInterface.GetAllNetworkInterfaces();

        long received = 0, sent = 0;
        foreach (var adapter in _interfaces)
        {
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var stats = adapter.GetIPv4Statistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
            catch (NetworkInformationException)
            {
                // adapter disappeared between enumeration and query
            }
        }

        double seconds = (now - _prevTimestamp) / (double)Stopwatch.Frequency;
        if (_prevTimestamp != 0 && seconds > 0.05)
        {
            NetDownBytesPerSecond = Math.Max(0, (received - _prevReceived) / seconds);
            NetUpBytesPerSecond = Math.Max(0, (sent - _prevSent) / seconds);
        }

        _prevReceived = received;
        _prevSent = sent;
        _prevTimestamp = now;
        NetworkAvailable = true;
    }
}
