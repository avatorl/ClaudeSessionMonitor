// Asks Windows how fast the processor runs, in which power mode the PC is, where its power comes from and, where known, how warm it
// is and how much power the processor uses. It only reads, and needs no administrator rights.
using System.Runtime.InteropServices;

namespace VitalSignsStrip.Core;

public sealed class CpuSpeedMeter : IDisposable
{
    // The counters. Each one is zero if this PC doesn't have it.
    private readonly WindowsCounters _counters = new();
    private IntPtr _speed, _heat, _heatLimit, _power;
    private bool _opened;
    private double _base;

    private readonly SlowWatch _slow = new();
    private Moment _lookedAt;
    // Set from the window's thread, and obeyed at the next look, which runs on another one.
    private volatile bool _afresh = true;

    // Windows reports the power mode by calling "_modeChanged", right after registering and at every change. The field keeps that
    // function alive for as long as Windows may call it.
    private volatile int _mode = (int)PowerMode.Unknown;
    private ModeChanged? _modeChanged;
    private IntPtr _registration;

    // Forgets the previous look, so that the next result doesn't cover a pause.
    public void Reset() => _afresh = true;

    // The speed since the previous look, and everything else as it is now. "use" is how busy the processor was in that time; without
    // it there is no speed either, because this is then only the start of the measuring.
    public CpuSpeed Read(int? use)
    {
        Open();
        _counters.Collect();
        bool first = _afresh;
        _afresh = false;
        var now = Moment.Now;
        var covered = now - _lookedAt;
        _lookedAt = now;
        if (first) _slow.Reset();

        // Windows gives percent of the base speed, such as 195. Zero would mean that the processor stood still: it is not known then,
        // as in some virtual machines.
        // Not used on purpose: "Processor Frequency" and "% Performance Limit". On the PC where this was made they said 801 MHz and 33%
        // while the processor ran at 4.5 GHz (1 January 2027).
        double? speed = first || use == null ? null : WindowsCounters.Values(_speed).Select(one => (double?)one.Value / 100).FirstOrDefault(value => value > 0);
        var (source, saver) = Source();
        var mode = (PowerMode)_mode;
        return new(speed, _base, use)
        {
            Measurable = _speed != IntPtr.Zero && _base > 0,
            HeldBack = _slow.Add(use, speed, covered),
            Mode = saver ? PowerMode.EnergySaver : Enum.IsDefined(mode) ? mode : PowerMode.Unknown,
            Source = source,
            Watts = first ? null : PackagePower(WindowsCounters.Values(_power)),
            Celsius = Warmest(WindowsCounters.Values(_heat)),
            LimitedByHeat = WindowsCounters.Values(_heatLimit).Any(one => one.Value is > 0 and < 100),
        };
    }

    // The power of all processors in watts. Windows gives milliwatts for several parts of each; "PKG" is the whole chip, which
    // contains the others. Empty if the PC doesn't measure it.
    public static double? PackagePower(IEnumerable<(string Name, double Value)> meters)
    {
        double sum = meters.Where(one => one.Name.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)).Sum(one => one.Value) / 1000;
        return sum > 0 ? sum : null;
    }

    // The warmest sensor in °C. Windows gives tenths of a degree above absolute zero. Many PCs have a sensor that always says 27.85 °C
    // or nothing sensible, so only values that a running PC can have are believed.
    public static double? Warmest(IEnumerable<(string Name, double Value)> sensors) =>
        sensors.Select(one => (double?)(one.Value / 10 - 273.15)).Where(value => value is > 30 and < 125).Max();

    // Prepares everything at the first look. The very first use of Windows' counters took about 0.3 seconds, so never call this from
    // the window's thread.
    private void Open()
    {
        if (_opened) return;
        _opened = true;
        _base = BaseGhz();
        if (_counters.Open())
        {
            _speed = _counters.Add(@"\Processor Information(_Total)\% Processor Performance");
            _heat = _counters.Add(@"\Thermal Zone Information(*)\High Precision Temperature");
            _heatLimit = _counters.Add(@"\Thermal Zone Information(*)\% Passive Limit");
            _power = _counters.Add(@"\Energy Meter(*)\Power");
        }
        // Version 2 of the question also knows the game mode. If Windows refuses, the mode stays unknown.
        _modeChanged = (mode, _) => _mode = mode;
        if (PowerRegisterForEffectivePowerModeNotifications(2, _modeChanged, IntPtr.Zero, out _registration) != 0) _registration = IntPtr.Zero;
    }

    // The base speed in GHz, which doesn't change. A processor with two kinds of cores has two; the average fits the speed, which is
    // also an average of all cores. 0 if Windows doesn't tell.
    private static double BaseGhz()
    {
        // For each core six numbers of 4 bytes; the second is its base speed in MHz.
        const int each = 24;
        var cores = new byte[Environment.ProcessorCount * each];
        if (CallNtPowerInformation(11 /* about the processor */, IntPtr.Zero, 0, cores, cores.Length) != 0) return 0;
        return Enumerable.Range(0, cores.Length / each).Average(core => BitConverter.ToUInt32(cores, core * each + 4)) / 1000.0;
    }

    // The power source, empty without a battery, and whether Windows' energy saver is on.
    private static (PowerSource? Source, bool Saver) Source()
    {
        if (!GetSystemPowerStatus(out var status)) return (null, false);
        bool saver = status.Saver == 1;
        // 128: no battery. 255: unknown, in both fields.
        if (status.Battery == 255 || (status.Battery & 128) != 0 || status.PluggedIn > 1) return (null, saver);
        var source = new PowerSource(status.PluggedIn == 1, status.Percent <= 100 ? status.Percent : null);

        // The energy in milliwatt-hours and the flow in milliwatts.
        var battery = new byte[32];
        if (CallNtPowerInformation(5 /* about the battery */, IntPtr.Zero, 0, battery, battery.Length) != 0) return (source, saver);
        return (WithEnergy(source, BitConverter.ToUInt32(battery, 8), BitConverter.ToUInt32(battery, 12), BitConverter.ToInt32(battery, 16)), saver);
    }

    // Adds the energy in the battery and its flow. Some batteries only count in percent or don't know; such amounts are left out.
    public static PowerSource WithEnergy(PowerSource source, uint full, uint left, int flow) => source with
    {
        Full = full is > 2000 and < 1_000_000 && left <= full ? full / 1000.0 : null,
        Left = full is > 2000 and < 1_000_000 && left <= full ? left / 1000.0 : null,
        Watts = Math.Abs((long)flow) < 1_000_000 ? flow / 1000.0 : null,
    };

    // Ends the reports about the power mode, and closes the counters. Windows waits here until no report is under way.
    public void Dispose()
    {
        if (_registration != IntPtr.Zero) _ = PowerUnregisterFromEffectivePowerModeNotifications(_registration);
        _registration = IntPtr.Zero;
        _counters.Dispose();
    }

    // Declarations of the Windows functions used above.
    private delegate void ModeChanged(int mode, IntPtr context);
    [StructLayout(LayoutKind.Sequential)] private struct PowerStatus { public byte PluggedIn, Battery, Percent, Saver; public int SecondsLeft, SecondsFull; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("powrprof.dll")] private static extern uint CallNtPowerInformation(int about, IntPtr input, int inputSize, byte[] output, int outputSize);
    [DllImport("powrprof.dll")] private static extern int PowerRegisterForEffectivePowerModeNotifications(uint version, ModeChanged changed, IntPtr context, out IntPtr registration);
    [DllImport("powrprof.dll")] private static extern int PowerUnregisterFromEffectivePowerModeNotifications(IntPtr registration);
}
