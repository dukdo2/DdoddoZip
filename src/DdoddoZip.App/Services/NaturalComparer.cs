namespace DdoddoZip.App.Services;

/// <summary>
/// Explorer-style "natural" name order without P/Invoke or allocation: runs of digits compare by
/// value ("file2" before "file10"), everything else compares ignoring case.
/// </summary>
public static class NaturalComparer
{
    public static int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;

        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            char ca = a[i], cb = b[j];
            if (char.IsAsciiDigit(ca) && char.IsAsciiDigit(cb))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                int zi = si, zj = sj;
                while (zi < i - 1 && a[zi] == '0') zi++;   // skip leading zeros (keep one digit)
                while (zj < j - 1 && b[zj] == '0') zj++;
                int li = i - zi, lj = j - zj;
                if (li != lj) return li < lj ? -1 : 1;     // more digits = bigger number
                for (int k = 0; k < li; k++)
                {
                    int d = a[zi + k] - b[zj + k];
                    if (d != 0) return d < 0 ? -1 : 1;
                }
                // Same value: fewer leading zeros first, so the order stays stable.
                int zeros = (zi - si) - (zj - sj);
                if (zeros != 0) return zeros < 0 ? -1 : 1;
                continue;
            }

            if (ca != cb)
            {
                char ua = char.ToUpperInvariant(ca), ub = char.ToUpperInvariant(cb);
                if (ua != ub) return ua < ub ? -1 : 1;
            }
            i++;
            j++;
        }
        int rest = (a.Length - i) - (b.Length - j);
        return rest == 0 ? 0 : rest < 0 ? -1 : 1;
    }
}
