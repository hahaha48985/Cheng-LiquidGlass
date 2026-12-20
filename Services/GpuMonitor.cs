using System.Diagnostics;

namespace TopBar.Services;

/// <summary>Sample hardware engines in the background. Sum processes on the same
/// engine and report the busiest engine across the available adapters.</summary>
internal sealed class GpuMonitor
{
    private readonly PerformanceCounterCategory _category = new("GPU Engine");
    private Dictionary<string, CounterSample> _previous = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _retry;

    public double? Sample()
    {
        if (DateTime.UtcNow < _retry) return null;
        try
        {
            var counters = _category.ReadCategory()["Utilization Percentage"];
            if (counters == null) throw new InvalidOperationException();
            var current = new Dictionary<string, CounterSample>(StringComparer.OrdinalIgnoreCase);
            var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (InstanceData entry in counters.Values)
            {
                string name = entry.InstanceName;
                int adapter = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                if (adapter < 0) continue;
                current[name] = entry.Sample;
                if (!_previous.TryGetValue(name, out var before)) continue;
                double busy = CounterSample.Calculate(before, entry.Sample);
                if (!double.IsFinite(busy) || busy < 0) continue;
                string engine = name[adapter..];
                sums[engine] = sums.GetValueOrDefault(engine) + busy;
            }
            _previous = current;
            return sums.Count == 0 ? null : Math.Clamp(sums.Values.Max(), 0, 100);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
            or UnauthorizedAccessException or PlatformNotSupportedException or System.Security.SecurityException)
        {
            _retry = DateTime.UtcNow.AddMinutes(1);
            _previous.Clear();
            return null;
        }
    }
}
