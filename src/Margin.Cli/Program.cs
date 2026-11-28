using System.Text.Encodings.Web;
using System.Text.Json;
using Margin.Core;

// margin-cli: look inside a book, export it for the companion service, or — for an AI agent that
// answers questions about a book itself — work only with the part the reader has read.
//
//   margin-cli info BOOK.epub
//   margin-cli export BOOK.epub OUT.json
//   margin-cli chapters BOOK.epub
//   margin-cli horizon BOOK.epub WHERE                       where the reader is
//   margin-cli read BOOK.epub WHERE --chapter-text N          a chapter, cut at the horizon
//   margin-cli search BOOK.epub WHERE "QUERY" [--k 6]          passages read, best first
//   margin-cli characters BOOK.epub WHERE                     people named so far
//   margin-cli check BOOK.epub WHERE --answer FILE|-          an answer checked against the unread part
//
// WHERE is one of: --chapter N (the end of chapter N, as numbered by `chapters`), --percent P,
// --text "the words just read", --position N. Everything but info is JSON on standard output, and
// no text past the horizon is ever printed.
// UTF-8 whatever the console's code page: book text has curly quotes and dashes that a Windows
// console would otherwise turn into plain quotes, breaking the JSON.
Console.OutputEncoding = new System.Text.UTF8Encoding(false);
Console.InputEncoding = new System.Text.UTF8Encoding(false);
var json = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

int Fail(string msg)
{
    Console.Error.WriteLine($"error: {msg}");
    return 1;
}

void Emit(object o) => Console.WriteLine(JsonSerializer.Serialize(o, json));

if (args.Length < 2)
    return Fail("usage: margin-cli info|export|chapters|horizon|read|search|characters|check BOOK.epub ... (see src/Margin.Cli/Program.cs)");

string[] valued = ["--chapter", "--percent", "--text", "--position", "--chapter-text", "--k", "--answer"];
string? Opt(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
// Positional arguments after the book: those that are neither options nor option values.
var positional = new List<string>();
for (int i = 2; i < args.Length; i++)
{
    if (valued.Contains(args[i])) { i++; continue; }
    if (!args[i].StartsWith("--")) positional.Add(args[i]);
}

Book book;
try
{
    book = EpubReader.Read(args[1]);
}
catch (Exception e) when (e is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or System.Xml.XmlException)
{
    return Fail($"cannot read {args[1]} as an EPUB: {e.Message}");
}

double Pct(int pos) => Math.Round(100.0 * pos / Math.Max(1, book.Length), 1);

int horizon = 0;
string? warning = null;
if (args[0] is "horizon" or "read" or "search" or "characters" or "check")
{
    try
    {
        int? ch = Opt("--chapter") is string c ? int.Parse(c) : null;
        double? pc = Opt("--percent") is string p ? double.Parse(p, System.Globalization.CultureInfo.InvariantCulture) : null;
        int? po = Opt("--position") is string s ? int.Parse(s) : null;
        (horizon, warning) = Spoilers.Resolve(book, ch, pc, Opt("--text"), po);
    }
    catch (Exception e) when (e is ArgumentException or FormatException)
    {
        return Fail(e.Message);
    }
}

object Where(int pos)
{
    var c = book.ChapterAt(Math.Max(0, pos - 1));
    return new Dictionary<string, object?>
    {
        ["position"] = pos,
        ["percent"] = Pct(pos),
        ["chapter"] = c.Index,
        ["chapter_title"] = c.Title,
        ["chapter_finished"] = pos >= c.End,
        ["warning"] = warning,
    };
}

switch (args[0])
{
    case "info":
        Console.WriteLine($"{book.Title} - {book.Author} ({book.Id}): {book.Length:N0} characters, {book.Blocks.Count:N0} blocks");
        foreach (var c in book.Chapters)
            Console.WriteLine($"  {c.Index,3} {c.Start,8:N0} {c.End - c.Start,8:N0}  {c.Title}");
        return 0;

    case "export" when args.Length >= 3:
        File.WriteAllText(args[2], JsonSerializer.Serialize(BookJson.From(book), BookJson.Options));
        Console.WriteLine($"wrote {args[2]}");
        return 0;

    case "chapters":
        Emit(new Dictionary<string, object>
        {
            ["title"] = book.Title,
            ["author"] = book.Author,
            ["characters"] = book.Length,
            ["chapters"] = book.Chapters.Select(c => new Dictionary<string, object>
            {
                ["index"] = c.Index, ["title"] = c.Title, ["starts_at_percent"] = Pct(c.Start), ["ends_at_percent"] = Pct(c.End),
            }),
        });
        return 0;

    case "horizon":
    {
        // The last words read, so the reader can confirm the place.
        var before = book.Text[Math.Max(0, horizon - 300)..horizon].TrimEnd();
        int cut = Math.Max(before.LastIndexOf('\n'), before.Length > 2 ? before.LastIndexOfAny(['.', '!', '?'], before.Length - 3) : -1);
        Emit(new Dictionary<string, object>
        {
            ["horizon"] = Where(horizon),
            ["last_words_read"] = before[(cut + 1)..].Trim(),
            ["finished_chapters"] = book.Chapters.Count(c => c.End <= horizon),
        });
        return 0;
    }

    case "read":
    {
        if (Opt("--chapter-text") is not string ct || !int.TryParse(ct, out int n) || n < 0 || n >= book.Chapters.Count)
            return Fail($"--chapter-text N (0-{book.Chapters.Count - 1}) is required");
        var text = Spoilers.ChapterText(book, horizon, n);
        if (text is null) return Fail($"chapter {n} starts after the horizon: the reader has not reached it");
        Emit(new Dictionary<string, object>
        {
            ["horizon"] = Where(horizon),
            ["chapter"] = n,
            ["chapter_title"] = book.Chapters[n].Title,
            ["cut_at_horizon"] = book.Chapters[n].End > horizon,
            ["text"] = text,
        });
        return 0;
    }

    case "search":
    {
        if (positional.Count != 1 || string.IsNullOrWhiteSpace(positional[0])) return Fail("usage: margin-cli search BOOK.epub WHERE \"QUERY\" [--k 6]");
        int k = Opt("--k") is string ks && int.TryParse(ks, out int kk) ? Math.Clamp(kk, 1, 20) : 6;
        Emit(new Dictionary<string, object>
        {
            ["horizon"] = Where(horizon),
            ["query"] = positional[0],
            ["passages"] = Spoilers.Search(book, horizon, positional[0], k).Select(p => new Dictionary<string, object>
            {
                ["chapter"] = p.Chapter, ["chapter_title"] = p.ChapterTitle, ["percent"] = Pct(p.Start), ["score"] = p.Score, ["text"] = p.Text,
            }),
        });
        return 0;
    }

    case "characters":
        Emit(new Dictionary<string, object>
        {
            ["horizon"] = Where(horizon),
            ["names"] = Spoilers.Characters(book, horizon).Select(c => new Dictionary<string, object>
            {
                ["name"] = c.Name, ["mentions"] = c.Mentions, ["first_chapter"] = c.FirstChapter, ["first_chapter_title"] = c.FirstChapterTitle,
            }),
        });
        return 0;

    case "check":
    {
        if (Opt("--answer") is not string a) return Fail("--answer FILE (or -) is required");
        string? answer = a == "-" ? Console.In.ReadToEnd() : File.Exists(a) ? File.ReadAllText(a) : null;
        if (answer is null) return Fail($"cannot read {a}");
        var r = Spoilers.CheckAnswer(book, horizon, answer);
        Emit(new Dictionary<string, object>
        {
            ["horizon"] = Where(horizon),
            ["ok"] = r.Ok,
            ["unseen_names"] = r.UnseenNames,
            ["text_from_unread_pages"] = r.UnreadPassages,
        });
        return 0;
    }

    default:
        return Fail($"unknown command {args[0]}");
}
