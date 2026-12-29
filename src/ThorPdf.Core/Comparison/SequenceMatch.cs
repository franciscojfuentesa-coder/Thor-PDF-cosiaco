namespace ThorPdf.Core.Comparison;

/// <summary>
/// Qué palabras de un texto siguen en el otro, en el mismo orden. Primero busca trozos que aparecen una sola vez en los dos, que son seguros, y después lo que queda entre ellos.
/// Tarda lo mismo con dos textos sin relación: cada paso tiene un tope, y lo que no se alcanza a emparejar queda como distinto, nunca como igual.
/// </summary>
public sealed class SequenceMatch
{
    private static readonly int[] Lengths = [8, 4, 2, 1];

    /// <summary>Diferencias que se siguen de una vez en un tramo.</summary>
    private const int MaxEdits = 900;

    private readonly int[] _a, _b;
    private readonly CancellationToken _ct;

    private SequenceMatch(int[] a, int[] b, CancellationToken ct)
    {
        (_a, _b, _ct) = (a, b, ct);
        Pair = new int[a.Length];
        Array.Fill(Pair, -1);
    }

    private int[] Pair { get; }

    /// <returns>Por cada elemento de <paramref name="a"/>, el que le corresponde en <paramref name="b"/>, o −1. Siempre creciente.</returns>
    public static int[] Find(int[] a, int[] b, CancellationToken ct)
    {
        var match = new SequenceMatch(a, b, ct);
        var pending = new Stack<(int A0, int A1, int B0, int B1, int From)>();
        pending.Push((0, a.Length, 0, b.Length, 0));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (a0, a1, b0, b1, from) = pending.Pop();
            while (a0 < a1 && b0 < b1 && a[a0] == b[b0]) match.Pair[a0++] = b0++;
            while (a0 < a1 && b0 < b1 && a[a1 - 1] == b[b1 - 1]) match.Pair[--a1] = --b1;
            if (a0 == a1 || b0 == b1) continue;
            if ((long)(a1 - a0) + (b1 - b0) <= 400 || !match.Split(a0, a1, b0, b1, from, pending)) match.Follow(a0, a1, b0, b1);
        }
        return match.Pair;
    }

    /// <summary>Empareja lo que es único en los dos tramos y deja anotado lo que queda entre medio.</summary>
    private bool Split(int a0, int a1, int b0, int b1, int from, Stack<(int, int, int, int, int)> pending)
    {
        for (int k = from; k < Lengths.Length; k++)
        {
            int length = Lengths[k];
            if (a1 - a0 < length || b1 - b0 < length) continue;
            var chain = Chain(Unique(a0, a1, b0, b1, length));
            if (chain.Count == 0) continue;
            int lastA = a0, lastB = b0;
            foreach (var (x, y) in chain)
            {
                for (int i = 0; i < length; i++)
                {
                    // Los trozos vecinos se pisan: se toma lo que falta.
                    if (x + i < lastA || y + i < lastB) continue;
                    if (x + i > lastA || y + i > lastB) pending.Push((lastA, x + i, lastB, y + i, k));
                    Pair[x + i] = y + i;
                    (lastA, lastB) = (x + i + 1, y + i + 1);
                }
            }
            if (lastA < a1 || lastB < b1) pending.Push((lastA, a1, lastB, b1, k));
            return true;
        }
        return false;
    }

    private List<(int A, int B)> Unique(int a0, int a1, int b0, int b1, int length)
    {
        const int Repeated = -2;
        var seen = new Dictionary<ulong, (int A, int B)>(Math.Min(a1 - a0, b1 - b0));
        for (int i = a0; i + length <= a1; i++)
        {
            ulong hash = Hash(_a, i, length);
            seen[hash] = seen.ContainsKey(hash) ? (Repeated, -1) : (i, -1);
        }
        _ct.ThrowIfCancellationRequested();
        for (int i = b0; i + length <= b1; i++)
        {
            ulong hash = Hash(_b, i, length);
            if (!seen.TryGetValue(hash, out var at) || at.A == Repeated) continue;
            seen[hash] = at.B == -1 ? (at.A, i) : (Repeated, -1);
        }
        var found = new List<(int A, int B)>();
        foreach (var (a, b) in seen.Values)
        {
            if (a >= 0 && b >= 0 && _a.AsSpan(a, length).SequenceEqual(_b.AsSpan(b, length))) found.Add((a, b));
        }
        found.Sort();
        return found;
    }

    private static ulong Hash(int[] items, int at, int length)
    {
        ulong hash = 14695981039346656037;
        for (int i = 0; i < length; i++) hash = (hash ^ (uint)items[at + i]) * 1099511628211 ^ (hash >> 29);
        return hash;
    }

    /// <summary>La cadena más larga que avanza en los dos textos. Lo que queda fuera cambió de lugar.</summary>
    private static List<(int A, int B)> Chain(List<(int A, int B)> pairs)
    {
        var ends = new List<int>();
        int[] previous = new int[pairs.Count];
        for (int i = 0; i < pairs.Count; i++)
        {
            int low = 0, high = ends.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (pairs[ends[middle]].B < pairs[i].B) low = middle + 1; else high = middle;
            }
            previous[i] = low > 0 ? ends[low - 1] : -1;
            if (low == ends.Count) ends.Add(i); else ends[low] = i;
        }
        var chain = new List<(int, int)>(ends.Count);
        for (int i = ends.Count > 0 ? ends[^1] : -1; i >= 0; i = previous[i]) chain.Add(pairs[i]);
        chain.Reverse();
        return chain;
    }

    /// <summary>El camino con menos diferencias (Myers). Si hay demasiadas, avanza hasta donde llegó y sigue desde ahí.</summary>
    private void Follow(int a0, int a1, int b0, int b1)
    {
        while (a0 < a1 && b0 < b1)
        {
            _ct.ThrowIfCancellationRequested();
            int n = a1 - a0, m = b1 - b0, most = Math.Min(MaxEdits, n + m), center = most + 1;
            int[] reach = new int[2 * most + 3];
            var steps = new List<int[]>();
            int endX = 0, endY = 0, endD = 0, endK = 0;
            bool done = false;
            for (int d = 0; d <= most && !done; d++)
            {
                for (int k = -d; k <= d; k += 2)
                {
                    int x = k == -d || (k != d && reach[center + k - 1] < reach[center + k + 1]) ? reach[center + k + 1] : reach[center + k - 1] + 1;
                    int y = x - k;
                    if (x > n || y > m || y < 0)
                    {
                        reach[center + k] = x > n ? n + 1 : x; // fuera del cuadro: no se sigue
                        continue;
                    }
                    while (x < n && y < m && _a[a0 + x] == _b[b0 + y]) (x, y) = (x + 1, y + 1);
                    reach[center + k] = x;
                    if (x + y > endX + endY || d == 0) (endX, endY, endD, endK) = (x, y, d, k);
                    if (x < n || y < m) continue;
                    (endX, endY, endD, endK, done) = (x, y, d, k, true);
                    break;
                }
                steps.Add(reach[(center - d - 1)..(center + d + 2)]);
            }
            // De vuelta por el camino, anotando lo que coincidió.
            for (int d = endD, k = endK, x = endX; ; d--)
            {
                int start = 0, before = 0;
                if (d > 0)
                {
                    int[] last = steps[d - 1]; // guarda las diagonales de −d a d
                    int At(int diagonal) => last[diagonal + d];
                    bool down = k == -d || (k != d && At(k - 1) < At(k + 1));
                    before = down ? k + 1 : k - 1;
                    start = down ? At(k + 1) : At(k - 1) + 1;
                }
                for (int i = x - 1; i >= start; i--) Pair[a0 + i] = b0 + i - k;
                if (d == 0) break;
                x = start > 0 && before == k - 1 ? start - 1 : start;
                k = before;
            }
            if (done || endX + endY == 0) return;
            (a0, b0) = (a0 + endX, b0 + endY);
        }
    }
}
