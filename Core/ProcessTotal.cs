// Adds up the lines of the process list, for the line "TOTAL" below them.
namespace VitalSignsStrip.Core;

// The use of everything that is listed: percent of the processor, bytes of memory, and the same for the graphics processor.
// A value is empty while it is not known.
public sealed record ProcessTotal(double? Cpu, long? Memory, double? Gpu, long? GpuMemory)
{
    // "lines" are the lines of the table, without the single processes of an expanded program, which its own line already
    // counts. "programs" are all programs behind these lines, also those that share a grey line: the use of the graphics
    // processor can't be added up from the lines, because its parts work side by side. As in the pie, the busiest part counts.
    public static ProcessTotal Of(IReadOnlyCollection<ProcessUse> lines, IEnumerable<ProcessUse> programs)
    {
        // An empty table uses nothing, which is known.
        if (lines.Count == 0) return new(0, 0, 0, 0);
        var shares = programs.SelectMany(p => p.Parts).Select(part => part.Gpu).OfType<GpuShare>().ToList();
        return new(
            lines.Any(p => p.Cpu != null) ? lines.Sum(p => p.Cpu ?? 0) : null,
            lines.Any(p => p.Memory != null) ? lines.Sum(p => p.Memory ?? 0) : null,
            GpuMeter.Busiest(shares),
            // A process with an unknown amount is left out, so that one wrong counter does not take the total away.
            shares.Any(share => share.Memory != null) ? shares.Sum(share => share.Memory ?? 0) : null);
    }

    // An amount of memory as a share of all there is, in percent with one decimal, because a filtered list can be small. Even
    // less than that is not called nothing. Empty if one of the two is not known.
    public static string Share(long? part, long? all)
    {
        if (part is not { } used || all is not > 0) return "";
        double percent = used * 100.0 / all.Value;
        return percent is > 0 and < 0.05 ? "<0.1%" : $"{percent:0.0}%";
    }
}
