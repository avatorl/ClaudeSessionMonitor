// A moment on a clock that only runs forward, for measuring how long ago something was. The normal clock is no use for
// that: when Windows or the user sets it back an hour, a waiting time of a second would take an hour and a second.
using System.Diagnostics;

namespace VitalSignsStrip.Core;

public readonly record struct Moment(long Ticks)
{
    // Counted from a year before Windows started, so that "default" (never) is always long ago.
    public static Moment Now => new(Stopwatch.GetElapsedTime(0).Ticks + TimeSpan.TicksPerDay * 365);

    // How much time lies between two moments, a moment some time later, and which of two is the earlier one.
    public static TimeSpan operator -(Moment later, Moment earlier) => new(later.Ticks - earlier.Ticks);
    public static Moment operator +(Moment moment, TimeSpan time) => new(moment.Ticks + time.Ticks);
    public static bool operator <(Moment a, Moment b) => a.Ticks < b.Ticks;
    public static bool operator >(Moment a, Moment b) => a.Ticks > b.Ticks;
}
