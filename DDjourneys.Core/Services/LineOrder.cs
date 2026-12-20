namespace DDjourneys.Core.Services;

/// <summary>
/// The order of line names as a passenger reads them: digit runs compare by value ("2" before "11", "S 2" before
/// "S 11"), everything else case-insensitively, spaces ignored. Ties fall back to ordinal so the order is total.
/// </summary>
public sealed class LineOrder : IComparer<string?>
{
	public static readonly LineOrder Instance = new();

	public int Compare(string? x, string? y)
	{
		if (ReferenceEquals(x, y)) return 0;
		if (x is null) return -1;
		if (y is null) return 1;

		int i = 0, j = 0;

		while (true)
		{
			while (i < x.Length && x[i] == ' ') i++;
			while (j < y.Length && y[j] == ' ') j++;

			if (i == x.Length || j == y.Length) break;

			if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
			{
				int si = i, sj = j;

				while (si < x.Length && x[si] == '0') si++;
				while (sj < y.Length && y[sj] == '0') sj++;

				int ei = si, ej = sj;

				while (ei < x.Length && char.IsAsciiDigit(x[ei])) ei++;
				while (ej < y.Length && char.IsAsciiDigit(y[ej])) ej++;

				int byLength = (ei - si).CompareTo(ej - sj);
				if (byLength != 0) return byLength;

				int byDigits = string.CompareOrdinal(x, si, y, sj, ei - si);
				if (byDigits != 0) return byDigits;

				i = ei;
				j = ej;
				continue;
			}

			int byChar = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
			if (byChar != 0) return byChar;

			i++;
			j++;
		}

		int byRest = (i == x.Length).CompareTo(j == y.Length);
		return byRest != 0 ? -byRest : string.CompareOrdinal(x, y);
	}
}
