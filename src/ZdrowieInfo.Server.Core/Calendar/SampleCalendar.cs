using System.Text.RegularExpressions;
using ZdrowieInfo.Server.Reports;

namespace ZdrowieInfo.Server.Calendar;

/// <summary>
/// Daty do kalendarza bez Claude (generator przykładowy, praca lokalna i testy): daty zapisane w zdaniach wpisu
/// („16.12.2026”, „1 stycznia 2027”, „od 1 stycznia” – rok z daty publikacji), późniejsze niż publikacja wpisu.
/// Tytuł i cytat to zdanie z datą. To nie jest analiza – prawdziwe daty wybiera model.
/// </summary>
public static partial class SampleCalendar
{
    private static readonly string[] Months =
        ["stycznia", "lutego", "marca", "kwietnia", "maja", "czerwca", "lipca", "sierpnia", "września", "października", "listopada", "grudnia"];

    [GeneratedRegex(@"\b(?<d>\d{1,2})\.(?<m>\d{1,2})\.(?<y>\d{4})\b|\b(?<d2>\d{1,2})\s+(?<mn>stycznia|lutego|marca|kwietnia|maja|czerwca|lipca|sierpnia|września|października|listopada|grudnia)(\s+(?<y2>\d{4}))?", RegexOptions.IgnoreCase)]
    private static partial Regex DateInText();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceBreak();

    public static List<CalendarDto> Find(IReadOnlyList<ReportInputItem> items, int maxPerItem = 3)
    {
        var result = new List<CalendarDto>();
        foreach (var item in items)
        {
            var published = item.PublishedOn ?? DateOnly.MinValue;
            var sentences = item.QuotableText.Split('\n').SelectMany(l => SentenceBreak().Split(l)).Select(s => s.Trim()).Where(s => s.Length > 0);
            var found = 0;
            foreach (var sentence in sentences)
            {
                foreach (Match m in DateInText().Matches(sentence))
                {
                    if (ToDate(m, published) is not { } date || date <= published) continue;
                    var title = sentence.Length > 120 ? sentence[..120].TrimEnd() + "…" : sentence;
                    result.Add(new CalendarDto { Date = date.ToString("yyyy-MM-dd"), Title = title, ItemId = item.Id, Quote = sentence });
                    if (++found == maxPerItem) break;
                }
                if (found == maxPerItem) break;
            }
        }
        return result;
    }

    private static DateOnly? ToDate(Match m, DateOnly published)
    {
        try
        {
            if (m.Groups["d"].Success)
                return new DateOnly(int.Parse(m.Groups["y"].Value), int.Parse(m.Groups["m"].Value), int.Parse(m.Groups["d"].Value));
            var month = Array.FindIndex(Months, x => x.Equals(m.Groups["mn"].Value, StringComparison.OrdinalIgnoreCase)) + 1;
            var day = int.Parse(m.Groups["d2"].Value);
            if (m.Groups["y2"].Success) return new DateOnly(int.Parse(m.Groups["y2"].Value), month, day);
            if (published == DateOnly.MinValue) return null;
            // Bez roku: najbliższy taki dzień po publikacji („od 1 stycznia” w grudniu to styczeń następnego roku).
            var candidate = new DateOnly(published.Year, month, day);
            return candidate > published ? candidate : candidate.AddYears(1);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
