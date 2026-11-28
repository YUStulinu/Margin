using Margin.Core;

namespace Margin.Tests;

/// <summary>margin-cli's horizon outside the app (Spoilers.cs): what an AI agent is given never runs
/// past the reader, and its answers are checked against the unread part.</summary>
public class SpoilerTests
{
    static Book Hound() => EpubReader.Read(TestBooks.Gutenberg.Single(p => p.Contains("hound")));

    [Fact]
    public void NothingReturnedRunsPastTheHorizon()
    {
        // The five books, at 12 random horizons each: search, chapter text and the character map stay
        // inside what has been read.
        var rnd = new Random(7);
        foreach (var path in TestBooks.Gutenberg)
        {
            var b = EpubReader.Read(path);
            var lower = Spoilers.LowercaseWords(b.Text);
            for (int n = 0; n < 12; n++)
            {
                int h = rnd.Next(b.Length / 20, b.Length);
                foreach (var p in Spoilers.Search(b, h, "the letter that night", 20))
                {
                    Assert.True(p.End <= h, $"{b.Title}: passage {p.Start}-{p.End} past {h}");
                    Assert.Equal(b.Text[p.Start..p.End], p.Text);
                }
                foreach (var c in b.Chapters)
                {
                    var t = Spoilers.ChapterText(b, h, c.Index);
                    if (c.Start >= h) Assert.Null(t);
                    else Assert.True(c.Start + t!.Length <= h);
                }
                var read = b.Text[..h];
                // A name may be joined across a line break or lose a final "'s"; each of its words is read text.
                foreach (var c in Spoilers.Characters(b, h))
                    foreach (var w in c.Name.Split(' ')) Assert.Contains(w, read);
            }
        }
    }

    [Fact]
    public void ResolvesWhereTheReaderIs()
    {
        var b = Hound();
        Assert.Equal(b.Chapters[8].End, Spoilers.Resolve(b, 8, null, null, null).Position);
        int half = Spoilers.Resolve(b, null, 50, null, null).Position;
        Assert.InRange(half, b.Length / 2, b.Length / 2 + 3000);
        Assert.Contains(b.Blocks, x => x.End == half);  // the end of a paragraph, not mid-word
        var (pos, warn) = Spoilers.Resolve(b, null, null, "go straight back to London instantly", null);
        Assert.EndsWith("instantly.”", b.Text[..pos]);  // the sentence's closing punctuation is read too
        Assert.Null(warn);
        Assert.NotNull(Spoilers.Resolve(b, null, null, "Sir Henry", null).Warning);  // many times: say so
        Assert.Throws<ArgumentException>(() => Spoilers.Resolve(b, null, null, "words that are not in this book", null));
        Assert.Throws<ArgumentException>(() => Spoilers.Resolve(b, 8, 50, null, null));
    }

    [Fact]
    public void AnAnswerNamingSomeoneNotYetMetIsFlagged()
    {
        var b = Hound();
        int ch6 = b.Chapters[8].End;  // the end of "Chapter 6. Baskerville Hall"
        var spoiler = Spoilers.CheckAnswer(b, ch6, "Miss Stapleton is not his sister: Beryl is really his wife.");
        Assert.False(spoiler.Ok);
        Assert.Equal(["Beryl"], spoiler.UnseenNames);
        Assert.True(Spoilers.CheckAnswer(b, ch6, "Miss Stapleton lives with her brother at Merripit House.").Ok);
        // At the end of the book the same answer is no spoiler.
        Assert.True(Spoilers.CheckAnswer(b, b.Length, "Miss Stapleton is not his sister: Beryl is really his wife.").Ok);
    }

    [Fact]
    public void AnAnswerQuotingUnreadPagesIsFlagged()
    {
        var b = Hound();
        int ch6 = b.Chapters[8].End;
        // Eight words from the last chapter, which the reader has not reached.
        int last = b.Chapters[^1].Start + 2000;
        var words = System.Text.RegularExpressions.Regex.Matches(b.Text[last..(last + 400)], @"[\p{L}\p{N}]+").Select(m => m.Value).Skip(3).Take(10);
        var quote = "As the book says, " + string.Join(" ", words) + ".";
        var r = Spoilers.CheckAnswer(b, ch6, quote);
        Assert.False(r.Ok);
        Assert.Single(r.UnreadPassages);
        Assert.True(Spoilers.CheckAnswer(b, b.Length, quote).Ok);
    }
}
