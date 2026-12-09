using Microsoft.EntityFrameworkCore;
using ZdrowieInfo.Server.Data;

namespace ZdrowieInfo.Server.Calendar;

/// <summary>Zapis i odczyt dat kalendarza.</summary>
public static class CalendarStore
{
    /// <summary>
    /// Najnowsza analiza wpisu zastępuje jego daty: dla każdego wpisu, który dostał nowe daty, stare (widoczne) znikają.
    /// Wpis bez nowych dat zachowuje dotychczasowe – model nie zawsze powtarza datę, a pominięcie nie jest zmianą terminu.
    /// Daty ukryte przez administratora zostają ukryte (ten sam wpis i dzień).
    /// </summary>
    public static async Task<int> ApplyAsync(ZdrowieInfoDbContext db, IReadOnlyList<NewCalendarEvent> events, long? reportId, CalendarOrigin origin,
        DateTimeOffset now, CancellationToken ct)
    {
        if (events.Count == 0) return 0;
        var items = events.Select(e => e.SourceItemId).Distinct().ToList();
        var existing = await db.CalendarEvents.Where(e => items.Contains(e.SourceItemId)).ToListAsync(ct);
        var dismissed = existing.Where(e => e.Dismissed).Select(e => (e.SourceItemId, e.Date)).ToHashSet();
        db.CalendarEvents.RemoveRange(existing.Where(e => !e.Dismissed));
        var added = 0;
        foreach (var e in events)
        {
            if (dismissed.Contains((e.SourceItemId, e.Date))) continue;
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

    /// <summary>Data w kalendarzu z nazwą źródła i adresem wpisu (do stron).</summary>
    public sealed record Entry(long Id, DateOnly Date, string Title, string Quote, string Source, string ItemTitle, string ItemUrl, long? ReportId);

    /// <summary>Widoczne daty z przedziału [from, to], po dacie.</summary>
    public static Task<List<Entry>> BetweenAsync(ZdrowieInfoDbContext db, DateOnly from, DateOnly to, CancellationToken ct = default) =>
        Query(db).Where(x => x.e.Date >= from && x.e.Date <= to)
            .OrderBy(x => x.e.Date).ThenBy(x => x.e.Id)
            .Select(x => new Entry(x.e.Id, x.e.Date, x.e.Title, x.e.Quote, x.Source, x.i.Title, x.i.Url, x.e.ReportId))
            .ToListAsync(ct);

    /// <summary>Widoczne daty dodane przy danym raporcie.</summary>
    public static Task<List<Entry>> FromReportAsync(ZdrowieInfoDbContext db, long reportId, CancellationToken ct = default) =>
        Query(db).Where(x => x.e.ReportId == reportId)
            .OrderBy(x => x.e.Date).ThenBy(x => x.e.Id)
            .Select(x => new Entry(x.e.Id, x.e.Date, x.e.Title, x.e.Quote, x.Source, x.i.Title, x.i.Url, x.e.ReportId))
            .ToListAsync(ct);

    private static IQueryable<Row> Query(ZdrowieInfoDbContext db) =>
        from e in db.CalendarEvents.AsNoTracking()
        join i in db.SourceItems on e.SourceItemId equals i.Id
        join s in db.Sources on i.SourceId equals s.Id
        where !e.Dismissed
        select new Row { e = e, i = i, Source = i.Origin != null ? i.Origin + " (wpis własny)" : s.Name };

    private sealed class Row
    {
        public required CalendarEvent e { get; init; }
        public required Sources.SourceItem i { get; init; }
        public required string Source { get; init; }
    }

    /// <summary>Ukrycie daty przez administratora.</summary>
    public static async Task<bool> DismissAsync(ZdrowieInfoDbContext db, long id, string by, DateTimeOffset now, CancellationToken ct = default) =>
        await db.CalendarEvents.Where(e => e.Id == id && !e.Dismissed)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Dismissed, true).SetProperty(e => e.DismissedBy, by).SetProperty(e => e.DismissedAt, now), ct) > 0;
}
