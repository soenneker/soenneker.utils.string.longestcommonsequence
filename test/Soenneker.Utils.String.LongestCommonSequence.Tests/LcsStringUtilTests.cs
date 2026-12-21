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

