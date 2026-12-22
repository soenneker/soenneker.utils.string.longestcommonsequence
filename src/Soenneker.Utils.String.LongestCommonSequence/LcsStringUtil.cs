using System;
using System.Numerics;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Diagnostics.Contracts;

namespace Soenneker.Utils.String.LongestCommonSequence;

/// <summary>
/// Compares strings using the longest common subsequence algorithm.
/// </summary>
public static class LcsStringUtil
{
    /// <summary>
    /// Calculates the final longest-common-subsequence dynamic-programming row for all prefixes of the second string.
    /// </summary>
    /// <param name="str1">The first string.</param>
    /// <param name="str2">The second string.</param>
    /// <returns>An array whose element at index <c>j</c> is the LCS length between <paramref name="str1"/> and the first <c>j</c> characters of <paramref name="str2"/>.</returns>
    [Pure]
    public static int[] CalculateSimilarityArray(string str1, string str2)
    {
        int m = str1.Length;
        int n = str2.Length;

        var lcsRow = new int[n + 1];

        if (n > 128 && m >= 16)
            FillLongScores(str1, str2, lcsRow);
        else if (m >= 8 && n is >= 4 and <= 64)
        {
            ulong increases = ShortIncreases(str1, str2);
            int total = 0;
            for (int i = 0; i < n; i++)
            {
                total += (int)((increases >> i) & 1);
                lcsRow[i + 1] = total;
            }
        }
        else if (m >= 16 && n > 64)
            BlockLength(str1, str2, System.Text.Ascii.IsValid(str2), lcsRow);
        else if (m != 0 && n != 0)
            FillRow(str1, str2, lcsRow);

        return lcsRow;
    }

    private static void FillLongScores(ReadOnlySpan<char> rows, ReadOnlySpan<char> columns, Span<int> scores)
    {
        // Every prefix past the shared run has an optimal alignment that includes it.
        int prefix = rows.CommonPrefixLength(columns);
        rows = rows[prefix..];
        columns = columns[prefix..];
        int m = rows.Length;
        int n = columns.Length;
        // Every matching row character advances one prefix until the repeated column value runs out.
        if (n >= 256 && m >= 16 && columns[0] == columns[^1] && !columns.ContainsAnyExcept(columns[0]))
        {
            int end = prefix + Math.Min(n, rows.Count(columns[0]));
            if (end > 0)
            {
                FillPrefix(scores[..(end + 1)]);
                scores[(end + 1)..].Fill(end);
            }

            return;
        }

        int matched = m > n && IsSubsequence(rows, columns) ? scores.Length - 1 : prefix;
        if (matched > 0)
            FillPrefix(scores[..(matched + 1)]);

        if (matched == scores.Length - 1)
            return;

        Span<int> output = scores[prefix..];
        if (n >= 256 && Math.Abs(m - n) <= 8 && TryNearScores(rows, columns, output))
            return;

        if (m >= 16 && n > 64)
            BlockLength(rows, columns, System.Text.Ascii.IsValid(columns), output);
        else if (m >= 8 && n is >= 4 and <= 64)
        {
            ulong increases = ShortIncreases(rows, columns);
            int total = prefix;
            for (int i = 0; i < n; i++)
            {
                total += (int)((increases >> i) & 1);
                output[i + 1] = total;
            }
        }
        else
        {
            if (prefix != 0)
                output.Fill(prefix);
            if (m != 0)
                FillRow(rows, columns, output);
        }
    }

    // ends[k] is the earliest row position after matching this prefix with at most k columns omitted.
    // The smallest feasible k gives the exact prefix score. The edit search bounds the number of positions to track.
    private static bool TryNearScores(ReadOnlySpan<char> rows, ReadOnlySpan<char> columns, Span<int> output)
    {
        int length = TryNearLength(rows, columns, Math.Clamp(columns.Length / 128, 4, 16));
        if (length < 0)
            return false;

        int omissions = columns.Length - length;
        // The number of omissions never decreases. Once it reaches the final count,
        // all remaining columns must increase the score.
        Span<int> ends = stackalloc int[omissions];
        ends.Clear();
        int skipped = 0;
        int j = 0;
        int prefix = output[0];
        for (; j < columns.Length && skipped + 1 < omissions; j++)
        {
            char c = columns[j];
            for (int k = omissions - 1; k >= skipped; k--)
            {
                int pos = ends[k];
                int stop = k == skipped ? rows.Length + 1 : ends[k - 1];
                // Skipping c already reaches stop. Search only where a match could improve it.
                if (pos < stop && pos < rows.Length)
                {
                    if (rows[pos] == c)
                    {
                        ends[k] = pos + 1;
                        continue;
                    }

                    int next = rows[pos..Math.Min(stop, rows.Length)].IndexOf(c);
                    if (next >= 0)
                        stop = pos + next + 1;
                }

                ends[k] = stop;
            }

            if (ends[skipped] > rows.Length)
                skipped++;

            output[j + 1] = prefix + j + 1 - skipped;
        }

        if (skipped < omissions)
        {
            // Only one more omission is possible. Match greedily to locate it.
            int pos = ends[skipped];
            int matched = j;
            while (matched < columns.Length)
            {
                int next = rows[pos..].IndexOf(columns[matched]);
                if (next < 0)
                    break;

                pos += next + 1;
                matched++;
                int run = rows[pos..].CommonPrefixLength(columns[matched..]);
                pos += run;
                matched += run;
            }

            for (; j < matched; j++)
                output[j + 1] = prefix + j + 1 - skipped;
        }

        for (; j < columns.Length; j++)
            output[j + 1] = prefix + j + 1 - omissions;

        return true;
    }

    /// <summary>
    /// Calculates the similarity between two strings.
    /// </summary>
    /// <param name="s1">The first string.</param>
    /// <param name="s2">The second string.</param>
    /// <returns>The similarity between the two strings as a double value.</returns>
    [Pure]
    public static double CalculateSimilarity(string s1, string s2)
    {
        if (s1 == s2)
            return 1;

        int lcsLength = CalculateLength(s1, s2);

        // Calculate similarity as a percentage
        double similarity = (double)lcsLength / Math.Max(s1.Length, s2.Length);

        return similarity;
    }

    private static void FillPrefix(Span<int> scores)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated && scores.Length >= Vector<int>.Count)
        {
            Vector<int> values = Vector<int>.Indices;
            var step = new Vector<int>(Vector<int>.Count);
            do
            {
                values.CopyTo(scores[i..]);
                values += step;
                i += Vector<int>.Count;
            } while (i <= scores.Length - Vector<int>.Count);
        }

        for (; i < scores.Length; i++)
            scores[i] = i;
    }

    private static int CalculateLength(string first, string second)
    {
        if (second.Length > first.Length)
            (first, second) = (second, first);

        ReadOnlySpan<char> rows = first;
        ReadOnlySpan<char> columns = second;
        int prefix = rows.CommonPrefixLength(columns);
        rows = rows[prefix..];
        columns = columns[prefix..];
        // The first remaining characters differ. A matching tail means exactly one substitution.
        if (rows.Length == columns.Length && columns.Length >= 8 && rows[^1] == columns[^1] && rows[1..].SequenceEqual(columns[1..]))
            return first.Length - 1;

        int suffix = !columns.IsEmpty && rows[^1] == columns[^1] ? CommonSuffix(rows, columns) : 0;
        columns = columns[..(columns.Length - suffix)];
        if (columns.IsEmpty)
            return prefix + suffix;

        rows = rows[..(rows.Length - suffix)];
        if (columns.Length == 1)
            return prefix + suffix + (rows.Contains(columns[0]) ? 1 : 0);

        if (columns.Length > 128 && rows.Length > columns.Length && IsSubsequence(rows, columns))
            return second.Length;

        if (columns.Length <= 3 && rows.Length <= 16)
        {
            Span<int> row = stackalloc int[columns.Length + 1];
            row.Clear();
            FillRow(rows, columns, row);
            return prefix + row[^1] + suffix;
        }

        if (columns.Length <= 64)
            return prefix + BitOperations.PopCount(ShortIncreases(rows, columns)) + suffix;

        if (columns.Length >= 256)
        {
            if (columns[0] == columns[^1] && !columns.ContainsAnyExcept(columns[0]))
                return prefix + suffix + Math.Min(columns.Length, rows.Count(columns[0]));

            int limit = Math.Min(128, rows.Length / 16);
            if (rows.Length - columns.Length <= limit)
            {
                int length = TryNearLength(rows, columns, limit);
                if (length >= 0)
                    return prefix + length + suffix;
            }
        }

        return prefix + BlockLength(rows, columns, System.Text.Ascii.IsValid(columns)) + suffix;
    }

    // An insertion/deletion path of length d has (m + n - d) / 2 matches.
    // The shared prefix is already removed, so diagonal zero starts at row zero.
    private static int TryNearLength(ReadOnlySpan<char> rows, ReadOnlySpan<char> columns, int limit)
    {
        int center = limit + 1;
        Span<int> furthest = stackalloc int[2 * center + 1];
        furthest[center] = 0;
        int target = rows.Length - columns.Length;
        int previous = 0;
        for (int d = 1; d <= limit; d++)
        {
            int best = 0;
            for (int k = -d; k <= d; k += 2)
            {
                int slot = center + k;
                int row = k == -d ? furthest[slot + 1] :
                    k == d ? furthest[slot - 1] + 1 : Math.Max(furthest[slot - 1] + 1, furthest[slot + 1]);
                int column = row - k;
                if (row < rows.Length && column < columns.Length && rows[row] == columns[column])
                    row += rows[row..].CommonPrefixLength(columns[column..]);

                if (k == target && row >= rows.Length)
                    return rows.Length - (d + target) / 2;

                furthest[slot] = row;
                best = Math.Max(best, row);
            }

            // Give unrelated strings to the block algorithm before the search fans out.
            if ((d & 3) == 0)
            {
                // After the first few edits, bail out if the best path is too dense
                // to finish within the length-based budget at its current pace.
                if (best - previous < 24 || (d >= 8 && best < (d - 1) * 16))
                    break;

                previous = best;
            }
        }

        return -1;
    }

    // A pattern of up to 64 UTF-16 code units fits in one word.
    private static ulong ShortIncreases(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        // Each set bit marks a column where the LCS length increases by one.
        ulong increases = 0;

        void Advance(ulong equal)
        {
            ulong candidates = increases | equal;
            ulong starts = (increases << 1) | 1;
            increases = candidates & ~unchecked(candidates - starts);
        }

        if (Vector256.IsHardwareAccelerated && pattern.Length <= Vector256<ushort>.Count)
        {
            Span<char> buffer = stackalloc char[Vector256<ushort>.Count];
            buffer.Clear();
            pattern.CopyTo(buffer);
            var units = Vector256.Create(MemoryMarshal.Cast<char, ushort>(buffer));
            uint valid = (1u << pattern.Length) - 1;
            foreach (char character in text)
            {
                var equal = Vector256.Equals(units, Vector256.Create((ushort)character));
                Advance(equal.ExtractMostSignificantBits() & valid);
            }
        }
        else if (Vector512.IsHardwareAccelerated && pattern.Length <= Vector512<ushort>.Count)
        {
            Span<char> buffer = stackalloc char[Vector512<ushort>.Count];
            buffer.Clear();
            pattern.CopyTo(buffer);
            var units = Vector512.Create(MemoryMarshal.Cast<char, ushort>(buffer));
            ulong valid = (1UL << pattern.Length) - 1;
            foreach (char character in text)
            {
                var equal = Vector512.Equals(units, Vector512.Create((ushort)character));
                Advance(equal.ExtractMostSignificantBits() & valid);
            }
        }
        else if (System.Text.Ascii.IsValid(pattern))
        {
            Span<ulong> matches = stackalloc ulong[128];
            matches.Clear();
            for (int i = 0; i < pattern.Length; i++)
                matches[pattern[i]] |= 1UL << i;

            foreach (char character in text)
                Advance(character < matches.Length ? matches[character] : 0);
        }
        else
        {
            Span<char> tail = stackalloc char[64];
            tail.Clear();
            pattern.CopyTo(tail);
            if (Vector512.IsHardwareAccelerated)
            {
                var lower = Vector512.Create(MemoryMarshal.Cast<char, ushort>(tail));
                var upper = Vector512.Create(MemoryMarshal.Cast<char, ushort>(tail[32..]));
                ulong valid = ulong.MaxValue >> (64 - pattern.Length);
                foreach (char character in text)
                {
                    Vector512<ushort> target = Vector512.Create((ushort)character);
                    ulong lo = Vector512.Equals(lower, target).ExtractMostSignificantBits();
                    ulong hi = Vector512.Equals(upper, target).ExtractMostSignificantBits();
                    Advance((lo | (hi << 32)) & valid);
                }
            }
            else
            {
                foreach (char character in text)
                    Advance(MatchBlock(pattern, tail, 0, character));
            }
        }

        return increases;
    }

    private static int BlockLength(ReadOnlySpan<char> rows, ReadOnlySpan<char> columns, bool ascii, Span<int> output = default)
    {
        int blocks = (columns.Length + 63) / 64;
        if (blocks == 2)
            return TwoBlockLength(rows, columns, ascii, output);

        // Use one mask row per distinct code unit. Fall back to direct comparisons
        // if probing fails or the pattern exceeds 1024 blocks.
        Span<int> symbols = stackalloc int[128];
        Span<int> offsets = stackalloc int[128];
        int alphabetSize = !ascii && blocks is >= 3 and <= 1024 ? MapSymbols(columns, symbols, offsets, blocks) : 0;
        bool mapped = alphabetSize != 0;
        if (ascii && blocks <= 1024)
        {
            offsets.Fill(-1);
            foreach (char c in columns)
            {
                if (offsets[c] < 0)
                    offsets[c] = alphabetSize++ * blocks;
            }
        }

        int maskLength = alphabetSize * blocks;
        int length = maskLength + blocks;
        ulong[]? rented = null;
        Span<ulong> buffer = length <= 256 ? stackalloc ulong[length] : (rented = ArrayPool<ulong>.Shared.Rent(length));
        try
        {
            Span<ulong> masks = buffer.Slice(0, maskLength);
            Span<char> tail = stackalloc char[64];
            if (!masks.IsEmpty)
            {
                masks.Clear();
                for (int i = 0; i < columns.Length; i++)
                {
                    int slot = mapped ? SymbolSlot(columns[i], symbols) : columns[i];
                    masks[offsets[slot] + (i >> 6)] |= 1UL << (i & 63);
                }
            }
            else if ((columns.Length & 63) != 0)
            {
                tail.Clear();
                columns[(columns.Length & ~63)..].CopyTo(tail);
            }

            Span<ulong> increases = buffer.Slice(maskLength, blocks);
            increases.Clear();
            foreach (char character in rows)
            {
                int offset = -1;
                if (mapped)
                {
                    int slot = SymbolSlot(character, symbols);
                    if (symbols[slot] == character + 1)
                        offset = offsets[slot];
                }
                else if (!masks.IsEmpty && character < 128)
                    offset = offsets[character];

                if (offset < 0 && !masks.IsEmpty)
                    continue;

                ulong shift = 1;
                ulong borrow = 0;
                ReadOnlySpan<ulong> matches = offset < 0 ? default : masks.Slice(offset, blocks);
                for (int block = 0; block < blocks; block++)
                {
                    ulong previous = increases[block];
                    ulong equal = matches.IsEmpty ? MatchBlock(columns, tail, block, character) : matches[block];
                    ulong candidates = previous | equal;
                    ulong starts = (previous << 1) | shift;
                    shift = previous >> 63;
                    UInt128 difference = unchecked((UInt128)candidates - starts - borrow);
                    borrow = (ulong)(difference >> 127);
                    increases[block] = candidates & ~unchecked((ulong)difference);
                }
            }

            if (!output.IsEmpty)
            {
                // Prefix sums of the increase bits reconstruct the complete final row.
                int total = output[0];
                for (int i = 0; i < columns.Length; i++)
                {
                    total += (int)((increases[i >> 6] >> (i & 63)) & 1);
                    output[i + 1] = total;
                }
                return total;
            }

            int result = 0;
            foreach (ulong word in increases)
                result += BitOperations.PopCount(word);
            return result;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<ulong>.Shared.Return(rented, clearArray: true);
        }
    }

    private static void FillRow(ReadOnlySpan<char> first, ReadOnlySpan<char> second, Span<int> row)
    {
        foreach (char character in first)
        {
            int diagonal = row[0];
            for (int j = 1; j < row.Length; j++)
            {
                int above = row[j];
                row[j] = character == second[j - 1] ? diagonal + 1 : Math.Max(above, row[j - 1]);
                diagonal = above;
            }
        }
    }

    /// <summary>
    /// Calculates the similarity between two strings as a percentage.
    /// </summary>
    /// <param name="s1">The first string.</param>
    /// <param name="s2">The second string.</param>
    /// <returns>The similarity between the two strings as a percentage.</returns>
    [Pure]
    public static double CalculateSimilarityPercentage(string s1, string s2)
    {
        double similarity = CalculateSimilarity(s1, s2);
        return similarity * 100;
    }

    private static int TwoBlockLength(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern, bool ascii, Span<int> output)
    {
        Span<UInt128> masks = stackalloc UInt128[128];
        Span<char> tail = stackalloc char[64];
        if (ascii)
        {
            masks.Clear();
            for (int i = 0; i < pattern.Length; i++)
                masks[pattern[i]] |= (UInt128)1 << i;
        }
        else if (pattern.Length < 128)
        {
            tail.Clear();
            pattern[64..].CopyTo(tail);
        }

        UInt128 increases = 0;
        foreach (char character in text)
        {
            UInt128 equal = ascii
                ? character < 128 ? masks[character] : 0
                : ((UInt128)MatchBlock(pattern, tail, 1, character) << 64) | MatchBlock(pattern, tail, 0, character);
            UInt128 candidates = increases | equal;
            UInt128 starts = (increases << 1) | 1;
            increases = candidates & ~unchecked(candidates - starts);
        }

        if (output.IsEmpty)
            return (int)UInt128.PopCount(increases);

        int total = output[0];
        for (int i = 0; i < pattern.Length; i++)
        {
            total += (int)((increases >> i) & 1);
            output[i + 1] = total;
        }
        return total;
    }

    // Greedily consume matching runs. A hit beyond the remaining length difference
    // would leave too few characters for the rest of the pattern.
    private static bool IsSubsequence(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        for (int attempt = 0; attempt < 4 && !pattern.IsEmpty; attempt++)
        {
            int skip = text[..(text.Length - pattern.Length + 1)].IndexOf(pattern[0]);
            if (skip < 0)
                return false;

            text = text[(skip + 1)..];
            pattern = pattern[1..];
            int run = text.CommonPrefixLength(pattern);
            text = text[run..];
            pattern = pattern[run..];
        }
        // For many small gaps a simple scan costs less than repeated vector searches.
        int matched = 0;
        int slack = text.Length - pattern.Length;
        for (int i = 0; matched < pattern.Length; i++)
        {
            if (text[i] == pattern[matched])
                matched++;
            else if (--slack < 0)
                return false;
        }

        return true;
    }

    private static int SymbolSlot(char value, ReadOnlySpan<int> symbols)
    {
        // Store value + 1 so NUL stays distinct from an empty slot.
        int slot = (value ^ (value >> 7)) & 127;
        for (int probe = 0; probe < 3 && symbols[slot] != 0 && symbols[slot] != value + 1; probe++)
            slot = (slot + 1) & 127;

        return slot;
    }

    private static int MapSymbols(ReadOnlySpan<char> pattern, Span<int> symbols, Span<int> offsets, int blocks)
    {
        // Assign consecutive mask rows so a small alphabet rents only the rows it uses.
        int count = 0;
        symbols.Clear();
        foreach (char value in pattern)
        {
            int slot = SymbolSlot(value, symbols);
            if (symbols[slot] == value + 1)
                continue;
            if (symbols[slot] != 0)
                return 0;

            symbols[slot] = value + 1;
            offsets[slot] = count++ * blocks;
        }

        return count;
    }

    private static int CommonSuffix(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        int length = Math.Min(left.Length, right.Length);
        int matched = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            while (length - matched >= 32)
            {
                var a = Vector512.Create(MemoryMarshal.Cast<char, ushort>(left[^(matched + 32)..]));
                var b = Vector512.Create(MemoryMarshal.Cast<char, ushort>(right[^(matched + 32)..]));
                uint different = ~(uint)Vector512.Equals(a, b).ExtractMostSignificantBits();
                if (different != 0)
                    return matched + BitOperations.LeadingZeroCount(different);

                matched += 32;
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            while (length - matched >= 16)
            {
                var a = Vector256.Create(MemoryMarshal.Cast<char, ushort>(left[^(matched + 16)..]));
                var b = Vector256.Create(MemoryMarshal.Cast<char, ushort>(right[^(matched + 16)..]));
                uint different = Vector256.Equals(a, b).ExtractMostSignificantBits() ^ 0xffffu;
                if (different != 0)
                    return matched + BitOperations.LeadingZeroCount(different) - 16;

                matched += 16;
            }
        }

        if (Vector128.IsHardwareAccelerated && length - matched >= 8)
        {
            var a = Vector128.Create(MemoryMarshal.Cast<char, ushort>(left[^(matched + 8)..]));
            var b = Vector128.Create(MemoryMarshal.Cast<char, ushort>(right[^(matched + 8)..]));
            uint different = Vector128.Equals(a, b).ExtractMostSignificantBits() ^ 0xffu;
            if (different != 0)
                return matched + BitOperations.LeadingZeroCount(different) - 24;

            matched += 8;
        }

        while (matched < length && left[^(matched + 1)] == right[^(matched + 1)])
            matched++;

        return matched;
    }

    private static ulong MatchBlock(ReadOnlySpan<char> pattern, ReadOnlySpan<char> tail, int block, char character)
    {
        int offset = block * 64;
        int remaining = pattern.Length - offset;
        ReadOnlySpan<ushort> units = MemoryMarshal.Cast<char, ushort>(remaining < 64 ? tail : pattern[offset..]);
        ulong matches = 0;
        if (!Vector128.IsHardwareAccelerated)
        {
            for (int i = 0; i < Math.Min(remaining, 64); i++)
                matches |= (units[i] == character ? 1UL : 0UL) << i;
            return matches;
        }

        Vector512<ushort> target = Vector512.Create((ushort)character);
        ulong lower = Vector512.Equals(Vector512.Create(units), target).ExtractMostSignificantBits();
        ulong upper = Vector512.Equals(Vector512.Create(units[32..]), target).ExtractMostSignificantBits();
        matches = lower | (upper << 32);

        // Padding cannot match, even when the input contains a null character.
        return remaining < 64 ? matches & (ulong.MaxValue >> (64 - remaining)) : matches;
    }
}
