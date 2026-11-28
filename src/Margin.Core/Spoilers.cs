using System.Text.RegularExpressions;

namespace Margin.Core;

/// <summary>
/// The reader's horizon outside the app, for an AI agent that answers questions about a book itself
/// (margin-cli): where the reader is, the text read so far, a search over it, the people met so far,
/// and a check of an answer against the part not yet read. Nothing past the horizon is ever returned
/// as text; the unread part is used only to check answers.
/// </summary>
public static partial class Spoilers
{
    /// <summary>The horizon from how the reader says where they are: the end of a chapter, a
    /// percentage (rounded to the end of its paragraph), or the words they just read (the end of their first occurrence). Returns the
    /// position and, for words found more than once, a warning.</summary>
    public static (int Position, string? Warning) Resolve(Book book, int? chapter, double? percent, string? text, int? position)
    {
        int given = (chapter is null ? 0 : 1) + (percent is null ? 0 : 1) + (text is null ? 0 : 1) + (position is null ? 0 : 1);
        if (given != 1) throw new ArgumentException("give exactly one of --chapter, --percent, --text, --position");
        if (chapter is int c)
        {
            if (c < 0 || c >= book.Chapters.Count) throw new ArgumentException($"chapter must be 0-{book.Chapters.Count - 1} (see: chapters)");
            return (book.Chapters[c].End, null);
        }
        if (percent is double p)
        {
            if (p < 0 || p > 100) throw new ArgumentException("percent must be 0-100");
            // To the end of the paragraph it falls in: a reader stops between paragraphs, not mid-word.
            int at = (int)Math.Round(book.Length * p / 100);
            return (at <= 0 ? 0 : book.Blocks[book.BlockAt(at - 1)].End, null);
        }
        if (position is int pos)
        {
            if (pos < 0 || pos > book.Length) throw new ArgumentException($"position must be 0-{book.Length}");
            return (pos, null);
        }
        var (start, end, count) = Find(book.Text, text!);
        if (start < 0) throw new ArgumentException("those words are not in the book (quote a sentence exactly as printed)");
        return (end, count > 1 ? $"those words occur {count} times; the first is used — quote more of the sentence to be sure" : null);
    }

    /// <summary>The first occurrence of `words`, ignoring case, punctuation and line breaks.</summary>
    static (int Start, int End, int Count) Find(string text, string words)
    {
        var ws = WordRx().Matches(words).Select(m => m.Value.ToLowerInvariant()).ToList();
        if (ws.Count == 0) return (-1, -1, 0);
        var tokens = WordRx().Matches(text).ToList();
        int first = -1, firstEnd = -1, count = 0;
        for (int i = 0; i + ws.Count <= tokens.Count; i++)
        {
            bool ok = true;
            for (int k = 0; k < ws.Count && ok; k++) ok = string.Equals(tokens[i + k].Value, ws[k], StringComparison.OrdinalIgnoreCase);
            if (!ok) continue;
            if (count++ == 0)
            {
                first = tokens[i].Index;
                var last = tokens[i + ws.Count - 1];
                firstEnd = last.Index + last.Length;
                // Take the sentence's closing punctuation and quote with it.
                while (firstEnd < text.Length && ".!?\"'”’)".Contains(text[firstEnd])) firstEnd++;
            }
        }
        return (first, firstEnd, count);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:['’][\p{L}]+)?")]
    private static partial Regex WordRx();

    /// <summary>The text of a chapter, cut at the horizon; null when the chapter starts after it.</summary>
    public static string? ChapterText(Book book, int position, int chapter)
    {
        var c = book.Chapters[chapter];
        if (c.Start >= position) return null;
        return book.Text[c.Start..Math.Min(c.End, position)];
    }

    public sealed record Passage(int Start, int End, int Chapter, string ChapterTitle, double Score, string Text);

    /// <summary>The passages read (paragraphs grouped to about 150 words, the last cut at the horizon)
    /// that best match a query, by BM25.</summary>
    public static List<Passage> Search(Book book, int position, string query, int k = 6)
    {
        var passages = new List<(int Start, int End, int Chapter)>();
        int s = -1, e = 0, ch = 0, words = 0;
        foreach (var b in book.Blocks)
        {
            if (b.Start >= position) break;
            if (s >= 0 && (b.Chapter != ch || words >= 150))
            {
                passages.Add((s, e, ch));
                s = -1;
                words = 0;
            }
            if (s < 0) (s, ch) = (b.Start, b.Chapter);
            e = Math.Min(b.End, position);
            words += b.Text.Count(char.IsWhiteSpace) + 1;
        }
        if (s >= 0) passages.Add((s, e, ch));

        var docs = passages.Select(p => Tokens(book.Text[p.Start..p.End])).ToList();
        var q = Tokens(query).Distinct().Where(t => !Stop.Contains(t)).ToList();
        if (q.Count == 0 || docs.Count == 0) return [];
        double avg = docs.Average(d => d.Count);
        var df = q.ToDictionary(t => t, t => docs.Count(d => d.Contains(t)));
        var scored = new List<(double Score, int I)>();
        for (int i = 0; i < docs.Count; i++)
        {
            double score = 0;
            var tf = docs[i].GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
            foreach (var t in q)
            {
                if (!tf.TryGetValue(t, out int f)) continue;
                double idf = Math.Log(1 + (docs.Count - df[t] + 0.5) / (df[t] + 0.5));
                score += idf * f * 2.2 / (f + 1.2 * (0.25 + 0.75 * docs[i].Count / avg));
            }
            if (score > 0) scored.Add((score, i));
        }
        return scored.OrderByDescending(x => x.Score).Take(k).Select(x =>
        {
            var p = passages[x.I];
            return new Passage(p.Start, p.End, p.Chapter, book.Chapters[p.Chapter].Title, Math.Round(x.Score, 2), book.Text[p.Start..p.End]);
        }).ToList();
    }

    static List<string> Tokens(string text) => WordRx().Matches(text).Select(m => m.Value.ToLowerInvariant()).ToList();

    static readonly HashSet<string> Stop = ["the", "a", "an", "of", "to", "and", "in", "is", "was", "it", "that", "he", "she", "his", "her", "who",
        "what", "why", "how", "did", "does", "do", "with", "for", "on", "at", "by", "be", "this", "as", "i", "you", "they", "them", "are", "were"];

    // ---- names: runs of capitalized words, with a title in front ("Mr. Darcy", "Long John Silver") ----

    static readonly HashSet<string> Titles = ["mr", "mrs", "miss", "ms", "dr", "sir", "lady", "lord", "captain", "colonel", "major", "inspector",
        "sergeant", "doctor", "professor", "mademoiselle", "monsieur", "madame", "squire", "aunt", "uncle"];
    static readonly HashSet<string> NotNames = ["i", "god", "heaven", "chapter", "christmas", "english", "french", "monday", "tuesday", "wednesday",
        "thursday", "friday", "saturday", "sunday", "january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
        "november", "december", "oh", "ah", "alas", "hullo", "hallo", "hush", "aye", "ay", "o"];

    [GeneratedRegex(@"[A-Za-z][A-Za-z'’\-]*\.?|[^\sA-Za-z]")]
    private static partial Regex NameTokenRx();

    [GeneratedRegex(@"\b[a-z][a-z'’]*\b")]
    private static partial Regex LowerRx();

    [GeneratedRegex(@"['’](s|t|ll|re|ve|d|m)$")]
    private static partial Regex SuffixRx();

    /// <summary>How often each word is written in lower case in a text: the book's own sense of what is
    /// an ordinary word ("Elizabeth" never is, "Will" often is).</summary>
    public static Dictionary<string, int> LowercaseWords(string text)
    {
        var d = new Dictionary<string, int>();
        foreach (Match m in LowerRx().Matches(text)) d[m.Value] = d.GetValueOrDefault(m.Value) + 1;
        return d;
    }

    static bool Capitalized(string t) => char.IsUpper(t[0]) && !(t.TrimEnd('.').Length > 1 && t.TrimEnd('.').All(c => !char.IsLower(c)));

    /// <summary>(name, offset) for each name in `text`, in order (a port of the companion's names.py).</summary>
    public static List<(string Name, int At)> Names(string text, Dictionary<string, int> lowercase)
    {
        bool Ordinary(string w)
        {
            w = SuffixRx().Replace(w, "");
            return NotNames.Contains(w.ToLowerInvariant()) || lowercase.GetValueOrDefault(w.ToLowerInvariant()) >= 1;
        }
        var toks = NameTokenRx().Matches(text).Select(m => (m.Value, m.Index)).ToList();
        var outp = new List<(string, int)>();
        int i = 0;
        while (i < toks.Count)
        {
            var (t, _) = toks[i];
            if (!(char.IsLetter(t[0]) && Capitalized(t))) { i++; continue; }
            int j = i;
            var run = new List<(string W, int At)>();
            while (j < toks.Count && char.IsLetter(toks[j].Value[0]) && Capitalized(toks[j].Value))
            {
                var w = toks[j].Value;
                run.Add((w, toks[j].Index));
                j++;
                if (w.EndsWith('.') && !Titles.Contains(w.TrimEnd('.').ToLowerInvariant())) break;  // a sentence ends inside the run
            }
            while (run.Count > 0 && !Titles.Contains(run[0].W.TrimEnd('.').ToLowerInvariant()) && Ordinary(run[0].W.TrimEnd('.'))) run.RemoveAt(0);
            while (run.Count > 0 && Titles.Contains(run[^1].W.TrimEnd('.').ToLowerInvariant())) run.RemoveAt(run.Count - 1);
            if (run.Count > 0)
            {
                var name = string.Join(" ", run.Select(r => Titles.Contains(r.W.TrimEnd('.').ToLowerInvariant()) ? r.W : r.W.TrimEnd('.')));
                name = Regex.Replace(name, "['’]s$", "");
                if (name.Replace(".", "").Length > 1 && !(run.Count == 1 && Ordinary(name))) outp.Add((name, run[0].At));
            }
            i = Math.Max(j, i + 1);
        }
        return outp;
    }

    /// <summary>The words of a name that identify a person (no titles): "Mr. Sherlock Holmes" -> Sherlock, Holmes.</summary>
    static IEnumerable<string> NameWords(string name) =>
        name.Split(' ').Select(w => w.TrimEnd('.')).Where(w => !Titles.Contains(w.ToLowerInvariant()) && w.Length > 1);

    public sealed record Character(string Name, int Mentions, int FirstChapter, string FirstChapterTitle);

    /// <summary>The people (and places) named in the text read, most mentioned first, with the chapter
    /// they first appear in.</summary>
    public static List<Character> Characters(Book book, int position, int top = 40)
    {
        var lower = LowercaseWords(book.Text);
        var read = book.Text[..position];
        var counts = new Dictionary<string, (int N, int First)>();
        foreach (var (n, at) in Names(read, lower))
        {
            var key = n;
            counts[key] = counts.TryGetValue(key, out var v) ? (v.N + 1, v.First) : (1, at);
        }
        return counts.Where(kv => kv.Value.N >= 2).OrderByDescending(kv => kv.Value.N).Take(top)
            .Select(kv => { var c = book.ChapterAt(kv.Value.First); return new Character(kv.Key, kv.Value.N, c.Index, c.Title); }).ToList();
    }

    public sealed record Check(bool Ok, List<string> UnseenNames, List<string> UnreadPassages);

    /// <summary>An answer checked against the unread part of the book: a name that appears there but
    /// nowhere in what has been read, and any run of 8 words that exists only after the horizon (a
    /// quotation from pages the reader has not reached). The read part is never returned.</summary>
    public static Check CheckAnswer(Book book, int position, string answer)
    {
        var lower = LowercaseWords(book.Text);
        var read = book.Text[..position];
        var unread = book.Text[position..];
        var readWords = new HashSet<string>(WordRx().Matches(read).Select(m => m.Value.ToLowerInvariant()));
        var unreadNames = new HashSet<string>(Names(unread, lower).SelectMany(n => NameWords(n.Name)), StringComparer.OrdinalIgnoreCase);
        var unseen = new List<string>();
        foreach (var (n, _) in Names(answer, lower))
        {
            // A name is unseen when one of its words is a name in the unread part and never even
            // written in the read part ("Beryl" before the reader meets her).
            var hidden = NameWords(n).Where(w => unreadNames.Contains(w) && !readWords.Contains(w.ToLowerInvariant())).ToList();
            if (hidden.Count > 0 && !unseen.Contains(n)) unseen.Add(n);
        }
        // 8-word runs of the answer, as quoted text, that occur in the unread part and not the read one.
        var aw = Tokens(answer);
        var readSeq = " " + string.Join(" ", Tokens(read)) + " ";
        var unreadSeq = " " + string.Join(" ", Tokens(unread)) + " ";
        var leaks = new List<string>();
        for (int i = 0; i + 8 <= aw.Count; i++)
        {
            var run = " " + string.Join(" ", aw.Skip(i).Take(8)) + " ";
            if (unreadSeq.Contains(run) && !readSeq.Contains(run))
            {
                var text = run.Trim();
                if (leaks.Count == 0 || !leaks[^1].Contains(string.Join(" ", aw.Skip(i).Take(7)))) leaks.Add(text);
                else leaks[^1] += " " + aw[i + 7];
            }
        }
        return new Check(unseen.Count == 0 && leaks.Count == 0, unseen, leaks);
    }
}
