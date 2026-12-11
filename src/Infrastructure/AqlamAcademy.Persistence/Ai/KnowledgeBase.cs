using System.Net;
using System.Text.RegularExpressions;
using AqlamAcademy.Domain.Assessments;
using AqlamAcademy.Domain.Courses;
using AqlamAcademy.Domain.Learning;

namespace AqlamAcademy.Infrastructure.Persistence.Ai;

/// <summary><paramref name="Header"/> is the lesson title and summary a first passage starts with; they help matching but are not part of an answer.</summary>
public sealed record Passage(Guid LessonId, string LessonTitle, int Position, string Text, HashSet<string> Tokens, string? Header = null);

public sealed record Retrieval(IReadOnlyList<Passage> Passages, double Coverage);

/// <summary>
/// What the tutor may read: the text of a course's lessons (title, summary, article body, names of attached files),
/// cut into short passages. Finding the passages for a question is plain word matching in Arabic and English, so it
/// needs no outside service and nothing leaves the platform until a passage is sent to the chosen model.
/// </summary>
public static partial class KnowledgeBase
{
    private const int PassageLength = 700;

    private static readonly HashSet<string> Stopwords = new(
        ("في من على الى عن ما ماذا هو هي هذا هذه ذلك تلك التي الذي الذين كيف لماذا هل متى اين كم او ان انا انت نحن مع كل بعد قبل ثم لا لم لن قد كان كانت يكون يمكن اريد اعرف اشرح لي لنا " +
         "the a an is are was were of to in on for and or what how why when where which who whom does do did be been it this that these those with from by as at can could would should please explain tell me i you we about not no").Split(' ')
            .Select(QuizGrading.NormalizeAnswer));

    /// <summary>Passages of the lessons a student may open now, in course order.</summary>
    public static List<Passage> Build(Course course, Func<CourseLesson, bool> isOpen)
    {
        var passages = new List<Passage>();
        foreach (var lesson in LessonAccess.VisibleLessons(course).Where(isOpen))
        {
            var header = string.Join("\n", new[] { lesson.Title, lesson.Summary }.Where(part => !string.IsNullOrWhiteSpace(part)));
            var text = string.Join("\n", new[] { header, Plain(lesson.Content), AttachedFiles(lesson) }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            var position = 0;
            foreach (var piece in Split(text))
                passages.Add(new Passage(lesson.Id, lesson.Title, position, piece, Tokenize(piece), position++ == 0 ? header : null));
        }
        return passages;
    }

    /// <summary>
    /// The best passages for a question and how much of the question they cover. Rare words weigh more than common
    /// ones; a word that appears nowhere in the materials lowers the coverage, which is how off-topic questions are caught.
    /// </summary>
    public static Retrieval Retrieve(IReadOnlyList<Passage> all, string question, Guid? focusLesson, int take = 4)
    {
        var words = Tokenize(question);
        if (words.Count == 0 || all.Count == 0)
            return new Retrieval([], 0);

        double Weight(string word) => Math.Log(1 + (double)all.Count / (1 + all.Count(p => Matches(p.Tokens, word))));
        var weights = words.ToDictionary(w => w, Weight);
        var total = weights.Values.Sum();

        var ranked = all
            .Select(p => (Passage: p, Score: words.Where(w => Matches(p.Tokens, w)).Sum(w => weights[w]) * (p.LessonId == focusLesson ? 1.25 : 1.0)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Take(take)
            .ToList();
        if (ranked.Count == 0)
            return new Retrieval([], 0);

        var covered = words.Where(w => ranked.Any(x => Matches(x.Passage.Tokens, w))).Sum(w => weights[w]);
        return new Retrieval(ranked.Select(x => x.Passage).ToList(), covered / total);
    }

    public static string Plain(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;
        var breaks = BlockTags().Replace(html, "\n");
        return Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(breaks, " ")), " ").Trim();
    }

    private static string AttachedFiles(CourseLesson lesson) =>
        lesson.Resources.Count == 0 ? string.Empty : string.Join(", ", lesson.Resources.Select(r => r.DisplayName));

    private static IEnumerable<string> Split(string text)
    {
        var current = new System.Text.StringBuilder();
        foreach (var sentence in Regex.Split(text, @"(?<=[\.\!\?؟۔\n])\s+").Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            if (current.Length > 0 && current.Length + sentence.Length > PassageLength)
            {
                yield return current.ToString().Trim();
                current.Clear();
            }
            current.Append(sentence.Trim()).Append(' ');
        }
        if (current.Length > 0)
            yield return current.ToString().Trim();
    }

    private static HashSet<string> Tokenize(string text) =>
        Words().Matches(QuizGrading.NormalizeAnswer(text)).Select(m => Stem(m.Value))
            .Where(w => w.Length >= 2 && !Stopwords.Contains(w)).ToHashSet();

    /// <summary>Light Arabic prefix removal (ال, وال, بال…) so "المقاومة" matches "مقاومة".</summary>
    private static string Stem(string word)
    {
        foreach (var prefix in new[] { "وال", "بال", "كال", "فال", "لل", "ال" })
            if (word.Length > prefix.Length + 2 && word.StartsWith(prefix, StringComparison.Ordinal))
                return word[prefix.Length..];
        return word;
    }

    /// <summary>The same word, or a longer/shorter form of it (plurals, suffixes): "resistance" ~ "resistances".</summary>
    private static bool Matches(HashSet<string> tokens, string word)
    {
        if (tokens.Contains(word))
            return true;
        if (word.Length < 4)
            return false;
        return tokens.Any(t => t.Length >= 4 && Math.Abs(t.Length - word.Length) <= 2 && (t.StartsWith(word, StringComparison.Ordinal) || word.StartsWith(t, StringComparison.Ordinal)));
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"</?(p|div|br|li|ul|ol|h[1-6]|tr)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTags();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t\r]+")]
    private static partial Regex Spaces();
}
