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

        if (m >= 8 && n is >= 4 and <= 64)
        {
            ulong increases = ShortIncreases(str1, str2);
            for (int i = 0; i < n; i++)
                lcsRow[i + 1] = lcsRow[i] + (int)((increases >> i) & 1);
        }
        else if (m >= 16 && n > 64)
            BlockLength(str1, str2, System.Text.Ascii.IsValid(str2), lcsRow);
        else if (m != 0 && n != 0)
            FillRow(str1, str2, lcsRow);

        return lcsRow;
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

    private static int CalculateLength(string first, string second)
    {
        if (second.Length > first.Length)
            (first, second) = (second, first);

        ReadOnlySpan<char> rows = first;
        ReadOnlySpan<char> columns = second;
        int prefix = rows.CommonPrefixLength(columns);
        rows = rows[prefix..];
        columns = columns[prefix..];
        int suffix = 0;
        while (suffix < columns.Length && rows[^(suffix + 1)] == columns[^(suffix + 1)])
            suffix++;

        columns = columns[..(columns.Length - suffix)];
        if (columns.IsEmpty)
            return prefix + suffix;

        rows = rows[..(rows.Length - suffix)];
        if (columns.Length == 1)
            return prefix + suffix + (rows.Contains(columns[0]) ? 1 : 0);

        if (columns.Length <= 3 && rows.Length <= 16)
        {
            Span<int> row = stackalloc int[columns.Length + 1];
            row.Clear();
            FillRow(rows, columns, row);
            return prefix + row[^1] + suffix;
        }

        if (columns.Length <= 64)
            return prefix + BitOperations.PopCount(ShortIncreases(rows, columns)) + suffix;

        return prefix + BlockLength(rows, columns, System.Text.Ascii.IsValid(columns)) + suffix;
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
            foreach (char character in text)
                Advance(MatchBlock(pattern, tail, 0, character));
        }

        return increases;
    }

    private static int BlockLength(ReadOnlySpan<char> rows, ReadOnlySpan<char> columns, bool ascii, Span<int> output = default)
    {
        int blocks = (columns.Length + 63) / 64;
        // Bound the lookup table to 1 MiB. For Unicode or very long patterns, compare
        // UTF-16 code units directly instead of allocating a mask per possible character.
        int maskLength = ascii && blocks <= 1024 ? 128 * blocks : 0;
        ulong[] rented = ArrayPool<ulong>.Shared.Rent(maskLength + blocks);
        try
        {
            Span<ulong> masks = rented.AsSpan(0, maskLength);
            Span<char> tail = stackalloc char[64];
            if (!masks.IsEmpty)
            {
                masks.Clear();
                for (int i = 0; i < columns.Length; i++)
                    masks[columns[i] * blocks + (i >> 6)] |= 1UL << (i & 63);
            }
            else if ((columns.Length & 63) != 0)
            {
                tail.Clear();
                columns[(columns.Length & ~63)..].CopyTo(tail);
            }

            Span<ulong> increases = rented.AsSpan(maskLength, blocks);
            increases.Clear();
            foreach (char character in rows)
            {
                if (!masks.IsEmpty && character >= 128)
                    continue;

                // Apply the same bit recurrence across words, propagating shift and subtraction separately.
                int offset = character * blocks;
                ulong shift = 1;
                ulong borrow = 0;
                for (int block = 0; block < blocks; block++)
                {
                    ulong previous = increases[block];
                    ulong equal = masks.IsEmpty
                        ? MatchBlock(columns, tail, block, character)
                        : masks[offset + block];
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
                for (int i = 0; i < columns.Length; i++)
                    output[i + 1] = output[i] + (int)((increases[i >> 6] >> (i & 63)) & 1);
                return output[^1];
            }

            int result = 0;
            foreach (ulong word in increases)
                result += BitOperations.PopCount(word);
            return result;
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(rented, clearArray: true);
        }
    }

    private static void FillRow(ReadOnlySpan<char> first, ReadOnlySpan<char> second, Span<int> row)
    {
        foreach (char character in first)
        {
            int diagonal = 0;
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

        Vector256<ushort> target = Vector256.Create((ushort)character);
        for (int i = 0; i < 64; i += Vector256<ushort>.Count)
        {
            Vector256<ushort> equal = Vector256.Equals(Vector256.Create(units[i..]), target);
            matches |= (ulong)equal.ExtractMostSignificantBits() << i;
        }

        // Padding cannot match, even when the input contains a null character.
        return remaining < 64 ? matches & (ulong.MaxValue >> (64 - remaining)) : matches;
    }
}
