using Microsoft.EntityFrameworkCore;
using ZdrowieInfo.Server.Data;

namespace ZdrowieInfo.Server.Calendar;

/// <summary>Zapis i odczyt dat kalendarza.</summary>
public static class CalendarStore
{
    /// <summary>
    /// Najnowsza analiza wpisu zastępuje jego daty: dla każdego wpisu, który dostał nowe daty, stare daty z analizy znikają.
    /// Wpis bez nowych dat zachowuje dotychczasowe – model nie zawsze powtarza datę, a pominięcie nie jest zmianą terminu.
    /// Daty ukryte, dodane albo poprawione przez administratora zostają, a analiza nie dodaje obok nich tego samego dnia.
    /// </summary>
    public static async Task<int> ApplyAsync(ZdrowieInfoDbContext db, IReadOnlyList<NewCalendarEvent> events, long? reportId, CalendarOrigin origin,
        DateTimeOffset now, CancellationToken ct)
    {
        if (events.Count == 0) return 0;
        var items = events.Select(e => (long?)e.SourceItemId).Distinct().ToList();
        var existing = await db.CalendarEvents.Where(e => items.Contains(e.SourceItemId)).ToListAsync(ct);
        var kept = existing.Where(e => e.Dismissed || e.Origin == CalendarOrigin.Manual).Select(e => (e.SourceItemId, e.Date)).ToHashSet();
        db.CalendarEvents.RemoveRange(existing.Where(e => !e.Dismissed && e.Origin != CalendarOrigin.Manual));
        var added = 0;
        foreach (var e in events)
        {
            if (kept.Contains(e.SourceItemId, e.Date)) continue;
            db.CalendarEvents.Add(new CalendarEvent
            {
                Date = e.Date, Title = e.Title, Quote = e.Quote, SourceItemId = e.SourceItemId,
                ReportId = reportId, Origin = origin, CreatedAt = now,
            });
            added++;
        }
        await db.SaveChangesAsync(ct);
        return added;
    }

    private static bool Contains(this HashSet<(long?, DateOnly)> set, long item, DateOnly date) => set.Contains((item, date));

    /// <summary>Data w kalendarzu z nazwą źródła i adresem wpisu (do stron). Data dodana ręcznie: bez wpisu.</summary>
    public sealed record Entry(long Id, DateOnly Date, string Title, string Quote, string Source, string? ItemTitle, string? ItemUrl, long? ReportId,
        string? Note = null, CalendarOrigin Origin = CalendarOrigin.Report, bool Dismissed = false);

    /// <summary>Widoczne daty z przedziału [from, to], po dacie.</summary>
    public static Task<List<Entry>> BetweenAsync(ZdrowieInfoDbContext db, DateOnly from, DateOnly to, CancellationToken ct = default) =>
        Project(Query(db).Where(x => !x.e.Dismissed && x.e.Date >= from && x.e.Date <= to)).ToListAsync(ct);

    /// <summary>Widoczne daty dodane przy danym raporcie.</summary>
    public static Task<List<Entry>> FromReportAsync(ZdrowieInfoDbContext db, long reportId, CancellationToken ct = default) =>
        Project(Query(db).Where(x => !x.e.Dismissed && x.e.ReportId == reportId)).ToListAsync(ct);

    /// <summary>Wszystkie daty (także ukryte) – do panelu.</summary>
    public static IQueryable<Row> Query(ZdrowieInfoDbContext db) =>
        from e in db.CalendarEvents.AsNoTracking()
        join i in db.SourceItems on e.SourceItemId equals i.Id into items
        from i in items.DefaultIfEmpty()
        join s in db.Sources on i.SourceId equals s.Id into sources
        from s in sources.DefaultIfEmpty()
        select new Row
        {
            e = e,
            ItemTitle = i == null ? null : i.Title,
            ItemUrl = i == null ? null : i.Url,
            Source = i == null ? "dodane ręcznie" : i.Origin != null ? i.Origin + " (wpis własny)" : s!.Name,
        };

    public static IQueryable<Entry> Project(IQueryable<Row> rows) =>
        rows.OrderBy(x => x.e.Date).ThenBy(x => x.e.Id)
            .Select(x => new Entry(x.e.Id, x.e.Date, x.e.Title, x.e.Quote, x.Source, x.ItemTitle, x.ItemUrl, x.e.ReportId, x.e.Note, x.e.Origin, x.e.Dismissed));

    public sealed class Row
    {
        public required CalendarEvent e { get; init; }
        public string? ItemTitle { get; init; }
        public string? ItemUrl { get; init; }
        public required string Source { get; init; }
    }

    /// <summary>Ukrycie daty przez administratora.</summary>
    public static async Task<bool> DismissAsync(ZdrowieInfoDbContext db, long id, string by, DateTimeOffset now, CancellationToken ct = default) =>
        await db.CalendarEvents.Where(e => e.Id == id && !e.Dismissed)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Dismissed, true).SetProperty(e => e.DismissedBy, by).SetProperty(e => e.DismissedAt, now), ct) > 0;
}
