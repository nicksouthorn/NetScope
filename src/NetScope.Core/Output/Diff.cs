using NetScope.Core.Models;
using NetScope.Core.Targets;

namespace NetScope.Core.Output;

public enum DiffKind { Context, Added, Removed, Header }

/// <summary>One line of a diff. Line numbers are 1-based and 0 when not applicable.</summary>
public sealed record DiffLine(DiffKind Kind, string Text, int OldNumber = 0, int NewNumber = 0)
{
    /// <summary>The line as it appears in unified diff format.</summary>
    public string Unified => Kind switch
    {
        DiffKind.Added => "+" + Text,
        DiffKind.Removed => "-" + Text,
        DiffKind.Context => " " + Text,
        _ => Text,
    };
}

/// <summary>A line diff using Myers' algorithm, the one git uses by default.</summary>
public static class LineDiff
{
    private const int MaximumDistance = 4000;

    public static List<DiffLine> Compare(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var start = 0;
        while (start < before.Count && start < after.Count && before[start] == after[start]) start++;
        var end = 0;
        while (end < before.Count - start && end < after.Count - start && before[^(end + 1)] == after[^(end + 1)]) end++;

        var result = new List<DiffLine>();
        for (var i = 0; i < start; i++) result.Add(new(DiffKind.Context, before[i], i + 1, i + 1));
        Middle(before, after, start, before.Count - end, after.Count - end, result);
        for (var i = end; i > 0; i--)
            result.Add(new(DiffKind.Context, before[^i], before.Count - i + 1, after.Count - i + 1));
        return result;
    }

    private static void Middle(IReadOnlyList<string> a, IReadOnlyList<string> b, int start, int aEnd, int bEnd, List<DiffLine> result)
    {
        int n = aEnd - start, m = bEnd - start;
        var max = Math.Min(n + m, MaximumDistance);
        var v = new int[2 * max + 3];
        var offset = max + 1;
        var trace = new List<int[]>();
        var found = false;

        for (var d = 0; d <= max && !found; d++)
        {
            // Only diagonals -d-1..d+1 are read while backtracking at distance d.
            trace.Add(v[(offset - d - 1)..(offset + d + 2)]);
            for (var k = -d; k <= d && !found; k += 2)
            {
                var x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]) ? v[offset + k + 1] : v[offset + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[start + x] == b[start + y]) { x++; y++; }
                v[offset + k] = x;
                found = x >= n && y >= m;
            }
        }

        if (!found) // Too different to align: show everything removed, then everything added.
        {
            for (var i = start; i < aEnd; i++) result.Add(new(DiffKind.Removed, a[i], OldNumber: i + 1));
            for (var i = start; i < bEnd; i++) result.Add(new(DiffKind.Added, b[i], NewNumber: i + 1));
            return;
        }

        var lines = new List<DiffLine>();
        for (int d = trace.Count - 1, x = n, y = m; d >= 0; d--)
        {
            var row = trace[d];
            int At(int k) => row[k + d + 1];
            var diagonal = x - y;
            var previous = diagonal == -d || (diagonal != d && At(diagonal - 1) < At(diagonal + 1)) ? diagonal + 1 : diagonal - 1;
            var previousX = d == 0 ? 0 : At(previous);
            var previousY = d == 0 ? 0 : previousX - previous;
            while (x > previousX && y > previousY)
            {
                x--; y--;
                lines.Add(new(DiffKind.Context, a[start + x], start + x + 1, start + y + 1));
            }
            if (d == 0) break;
            if (x == previousX) lines.Add(new(DiffKind.Added, b[start + previousY], NewNumber: start + previousY + 1));
            else lines.Add(new(DiffKind.Removed, a[start + previousX], OldNumber: start + previousX + 1));
            x = previousX;
            y = previousY;
        }
        lines.Reverse();
        result.AddRange(lines);
    }

    /// <summary>Keeps changed lines plus some context, grouped into git-style "@@" hunks.</summary>
    public static List<DiffLine> Hunks(IReadOnlyList<DiffLine> lines, int context = 3)
    {
        var keep = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind is not (DiffKind.Added or DiffKind.Removed)) continue;
            for (var j = Math.Max(0, i - context); j <= Math.Min(lines.Count - 1, i + context); j++) keep[j] = true;
        }

        var result = new List<DiffLine>();
        int oldSeen = 0, newSeen = 0;
        for (var i = 0; i < lines.Count;)
        {
            if (!keep[i])
            {
                if (lines[i].OldNumber > 0) oldSeen = lines[i].OldNumber;
                if (lines[i].NewNumber > 0) newSeen = lines[i].NewNumber;
                i++;
                continue;
            }
            var end = i;
            while (end < lines.Count && keep[end]) end++;
            var hunk = lines.Skip(i).Take(end - i).ToList();
            var oldCount = hunk.Count(l => l.Kind != DiffKind.Added);
            var newCount = hunk.Count(l => l.Kind != DiffKind.Removed);
            // As in git, an empty side is numbered with the line preceding the hunk.
            result.Add(new(DiffKind.Header,
                $"@@ -{(oldCount == 0 ? oldSeen : oldSeen + 1)},{oldCount} +{(newCount == 0 ? newSeen : newSeen + 1)},{newCount} @@"));
            result.AddRange(hunk);
            oldSeen += oldCount;
            newSeen += newCount;
            i = end;
        }
        return result;
    }
}

/// <summary>The outcome of comparing two scans.</summary>
public sealed record ScanComparison(int HostsAdded, int HostsRemoved, int HostsChanged, IReadOnlyList<DiffLine> Lines);

/// <summary>Compares two scans host by host, ignoring timing information.</summary>
public static class ScanDiff
{
    /// <summary>The stable text form of a host that is compared line by line.</summary>
    public static List<string> Describe(HostResult host)
    {
        var lines = new List<string>
        {
            $"host {host.Address}",
            $"  ping: {(host.PingReplied ? "reply" : "no reply")}",
            $"  hostname: {host.Hostname}",
            $"  mac: {host.MacAddress}",
            $"  manufacturer: {host.Manufacturer}",
        };
        lines.AddRange(host.Ports.OrderBy(p => p.Port).ThenBy(p => p.Protocol).Select(p => $"  port {p}"));
        lines.AddRange(host.Notes.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(n => $"  note: {n}"));
        lines.AddRange(host.Groups.Order(StringComparer.OrdinalIgnoreCase).Select(g => $"  group: {g}"));
        return lines;
    }

    public static ScanComparison Compare(ScanDocument before, ScanDocument after)
    {
        // An address that did not answer counts as absent.
        static Dictionary<string, HostResult> Index(ScanDocument scan) =>
            scan.Hosts.Where(h => h.IsUp).GroupBy(h => h.Address).ToDictionary(g => g.Key, g => g.Last());

        var old = Index(before);
        var current = Index(after);
        int added = 0, removed = 0, changed = 0, oldNumber = 0, newNumber = 0;
        var lines = new List<DiffLine>();

        foreach (var address in old.Keys.Union(current.Keys).OrderBy(IPv4.SortKey))
        {
            var a = old.TryGetValue(address, out var x) ? Describe(x) : [];
            var b = current.TryGetValue(address, out var y) ? Describe(y) : [];
            var diff = LineDiff.Compare(a, b);
            if (x is null) added++;
            else if (y is null) removed++;
            else if (diff.Any(l => l.Kind != DiffKind.Context)) changed++;

            lines.AddRange(diff.Select(l => l with
            {
                OldNumber = l.OldNumber > 0 ? l.OldNumber + oldNumber : 0,
                NewNumber = l.NewNumber > 0 ? l.NewNumber + newNumber : 0,
            }));
            oldNumber += a.Count;
            newNumber += b.Count;
        }
        return new ScanComparison(added, removed, changed, lines);
    }
}
