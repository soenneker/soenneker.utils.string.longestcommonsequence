using AwesomeAssertions;
using Soenneker.Tests.HostedUnit;


namespace Soenneker.Utils.String.LongestCommonSequence.Tests;

[ClassDataSource<Host>(Shared = SharedType.PerTestSession)]
public class LcsStringUtilTests : HostedUnitTest
{
    public LcsStringUtilTests(Host host) : base(host)
    {
    }

    [Test]
    public void Prefix_scores_can_use_matches_later_in_the_first_string()
    {
        string prefix = new string('x', 137);
        string tail = new string('z', 1024);
        string left = prefix + "abc" + tail + "b";
        string right = prefix + "bac" + tail + "!";
        int[] scores = LcsStringUtil.CalculateSimilarityArray(left, right);
        scores[prefix.Length + 1].Should().Be(prefix.Length + 1);
        scores[prefix.Length + 2].Should().Be(prefix.Length + 1);
        scores[prefix.Length + 3].Should().Be(prefix.Length + 2);
        scores[^2].Should().Be(prefix.Length + 2 + tail.Length);
        scores[^1].Should().Be(scores[^2]);
    }

    [Test]
    public void Repeated_columns_plateau_at_the_available_matches()
    {
        string prefix = new string('p', 40);
        string left = prefix + "b" + new string('a', 300) + "c";
        string right = prefix + new string('a', 512);
        int[] scores = LcsStringUtil.CalculateSimilarityArray(left, right);
        for (int i = 0; i < scores.Length; i++)
            scores[i].Should().Be(System.Math.Min(i, 340));
    }

    [Test]
    [Arguments(256)]
    [Arguments(512)]
    [Arguments(1024)]
    [Arguments(4096)]
    public void Distributed_edits_preserve_every_prefix_score(int length)
    {
        string left = new string('a', length);
        char[] changed = left.ToCharArray();
        changed[0] = 'b';
        changed[length / 2] = 'c';
        changed[^1] = 'd';
        string right = new string(changed);
        int[] scores = LcsStringUtil.CalculateSimilarityArray(left, right);
        int expected = 0;
        for (int i = 0; i < length; i++)
        {
            if (changed[i] == 'a')
                expected++;
            scores[i + 1].Should().Be(expected);
        }

        LcsStringUtil.CalculateSimilarity(left, right).Should().Be((double)expected / length);
        LcsStringUtil.CalculateSimilarity(right, left).Should().Be((double)expected / length);
    }

    [Test]
    [Arguments(0, 130)]
    [Arguments(3, 3)]
    [Arguments(32, 64)]
    [Arguments(90, 90)]
    [Arguments(200, 201)]
    public void CalculateSimilarityArray_preserves_scores_after_shared_prefix(int left, int right)
    {
        string prefix = new string('x', 160);
        int[] scores = LcsStringUtil.CalculateSimilarityArray(prefix + new string('a', left), prefix + "b" + new string('a', right));

        for (int i = 0; i <= prefix.Length; i++)
            scores[i].Should().Be(i);

        for (int i = 0; i <= right; i++)
            scores[prefix.Length + 1 + i].Should().Be(prefix.Length + System.Math.Min(i, left));
    }

    [Test]
    [Arguments(129)]
    [Arguments(513)]
    public void Interleaved_characters_and_a_missing_symbol_match_expected_scores(int length)
    {
        string pattern = new string('a', length / 2) + "\ud800" + new string('b', length - length / 2 - 1);
        string text = "!" + string.Join("!", pattern.ToCharArray()) + "!";
        string missing = text.Replace('\ud800', '?');

        LcsStringUtil.CalculateSimilarity(text, pattern).Should().Be((double)length / text.Length);
        LcsStringUtil.CalculateSimilarity(pattern, text).Should().Be((double)length / text.Length);
        LcsStringUtil.CalculateSimilarity(missing, pattern).Should().Be((double)(length - 1) / text.Length);
        LcsStringUtil.CalculateSimilarity(pattern, missing).Should().Be((double)(length - 1) / text.Length);

        int[] row = LcsStringUtil.CalculateSimilarityArray(text, pattern);
        for (int i = 0; i <= length; i++)
            row[i].Should().Be(i);
    }

    [Test]
    [Arguments(17)]
    [Arguments(24)]
    [Arguments(32)]
    [Arguments(33)]
    [Arguments(48)]
    [Arguments(64)]
    [Arguments(65)]
    [Arguments(127)]
    [Arguments(128)]
    [Arguments(129)]
    [Arguments(513)]
    public void Mixed_alphabets_match_the_reference_row(int length)
    {
        // The last five symbols share a lookup slot. Include NUL and unpaired UTF-16 code units.
        foreach (string alphabet in new[] { "abcd", "a\0\u00e9\u03a9\ud800", "\0\u0081\u0102\u0183\u0204" })
        {
            var random = new System.Random(length);
            string Make() => string.Create(length, alphabet, (result, chars) =>
            {
                for (int i = 0; i < result.Length; i++)
                    result[i] = chars[random.Next(chars.Length)];
            });

            string first = "!" + Make() + "?";
            string second = Make();
            var row = new int[length + 1];
            foreach (char c in first)
            {
                int diagonal = row[0];
                for (int j = 1; j <= length; j++)
                {
                    int above = row[j];
                    row[j] = c == second[j - 1] ? diagonal + 1 : System.Math.Max(above, row[j - 1]);
                    diagonal = above;
                }
            }

            LcsStringUtil.CalculateSimilarityArray(first, second).Should().Equal(row);
            LcsStringUtil.CalculateSimilarity(first, second).Should().Be((double)row[^1] / first.Length);
        }
    }

    [Test]
    [Arguments(3)]
    [Arguments(8)]
    [Arguments(16)]
    [Arguments(17)]
    [Arguments(63)]
    [Arguments(64)]
    [Arguments(65)]
    [Arguments(1027)]
    public void Unicode_and_null_characters_do_not_match_block_padding(int length)
    {
        string first = "λ" + new string('界', length - 2) + "\0";
        string second = "\0" + new string('界', length - 2) + "λ";
        int[] row = LcsStringUtil.CalculateSimilarityArray(first, second);
        row[1].Should().Be(1);
        row[^1].Should().Be(length - 2);
        LcsStringUtil.CalculateSimilarity(first, second).Should().Be((double)(length - 2) / length);
    }

    [Test]
    [Arguments(63)]
    [Arguments(64)]
    [Arguments(65)]
    [Arguments(128)]
    [Arguments(129)]
    [Arguments(1024)]
    [Arguments(1025)]
    public void Similarity_matches_full_row_across_word_boundaries(int width)
    {
        string columns = "a" + new string('b', width - 2) + "c";
        string rows = "\u00e9" + new string('b', width / 2) + "a" + new string('b', width / 2) + "d";
        int length = LcsStringUtil.CalculateSimilarityArray(rows, columns)[^1];
        LcsStringUtil.CalculateSimilarity(rows, columns).Should().Be((double)length / rows.Length);
    }

    [Test]
    [Arguments("", "", 1)]
    [Arguments("abc", "", 0)]
    [Arguments("", "xyz", 0)]
    [Arguments("kitten", "sitting", .5714)]
    [Arguments("kitten", "kitten", 1)]
    [Arguments("abc", "def", 0)]
    [Arguments("abcdef", "abc", .5)]
    [Arguments("abc", "abcd", .75)]
    [Arguments("this is sitting on a porch", "this is sitting", .5769)]
    [Arguments("the cat sat on a hat", "sad on a hat", .55)]
    [Arguments("this is a test", "this is another test", .7)]
    public void CalculateSimilarity_Returns_Correct_Similarity_Score(string str1, string str2, double expectedScore)
    {
        double similarityScore = LcsStringUtil.CalculateSimilarity(str1, str2);

        similarityScore.Should().BeApproximately(expectedScore, 0.001);
    }
}

