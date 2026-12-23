// Decides when the processor or memory use is high enough to be pointed out. There is one of these for each of the two.
namespace ClaudeSessionMonitor.Core;

public sealed class HighUse
{
    // From the first value on, the number is orange and appears in the strip. From the second on, it is red.
    public const int Orange = 75, Red = 90;

    private static readonly TimeSpan Stay = TimeSpan.FromSeconds(5);
    private DateTime _lastHigh = DateTime.MinValue;

    // Whether the strip should show this value. It stays for five seconds after it was last high. Otherwise the strip would
    // keep growing and shrinking, because the processor use often jumps up for just a second.
    public bool IsWorthShowing(int? percent, DateTime nowUtc)
    {
        if (percent >= Orange) _lastHigh = nowUtc;
        return percent != null && nowUtc - _lastHigh < Stay;
    }
}
