using Microsoft.EntityFrameworkCore;
using ZdrowieInfo.Server.Data;

namespace ZdrowieInfo.Server.Calendar;

public sealed record CalendarInput(DateOnly Date, string Title, string? Note);

public sealed record CalendarResult(bool Ok, long? Id = null, string? Error = null);

/// <summary>
/// Zarządzanie kalendarzem w panelu: dodanie daty, poprawka, ukrycie i przywrócenie, usunięcie. Data dodana albo poprawiona
/// przez administratora staje się „ręczna” – analiza raportów jej nie zastępuje (zostaje powiązanie z wpisem i cytat).
/// </summary>
public sealed class CalendarAdminService(IDbContextFactory<ZdrowieInfoDbContext> dbFactory, TimeProvider time)
{
    public async Task<CalendarResult> AddAsync(CalendarInput input, string by, CancellationToken ct = default)
    {
        if (Validate(input) is { } error) return new CalendarResult(false, Error: error);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var e = new CalendarEvent
        {
            Date = input.Date, Title = input.Title.Trim(), Quote = "", Note = Clean(input.Note), Origin = CalendarOrigin.Manual,
            CreatedAt = time.GetUtcNow(), CreatedBy = by,
        };
        db.CalendarEvents.Add(e);
        await db.SaveChangesAsync(ct);
        return new CalendarResult(true, e.Id);
    }

    public async Task<CalendarResult> UpdateAsync(long id, CalendarInput input, string by, CancellationToken ct = default)
    {
        if (Validate(input) is { } error) return new CalendarResult(false, id, error);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var e = await db.CalendarEvents.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return new CalendarResult(false, id, "Nie ma takiej daty.");
        e.Date = input.Date;
        e.Title = input.Title.Trim();
        e.Note = Clean(input.Note);
        e.Origin = CalendarOrigin.Manual; // poprawiona ręcznie – analiza jej nie nadpisze
        e.UpdatedAt = time.GetUtcNow();
        e.UpdatedBy = by;
        await db.SaveChangesAsync(ct);
        return new CalendarResult(true, id);
    }

    /// <summary>Ukrycie (dismiss) albo przywrócenie daty.</summary>
    public async Task<CalendarResult> SetHiddenAsync(long id, bool hidden, string by, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        var changed = await db.CalendarEvents.Where(x => x.Id == id && x.Dismissed != hidden)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Dismissed, hidden)
                .SetProperty(x => x.DismissedBy, hidden ? by : null)
                .SetProperty(x => x.DismissedAt, hidden ? now : null), ct);
        return changed > 0 ? new CalendarResult(true, id) : new CalendarResult(false, id, "Nie ma takiej daty albo stan się nie zmienił.");
    }

    /// <summary>Usunięcie na stałe. Data z analizy może wrócić przy kolejnej analizie wpisu – żeby nie wróciła, lepiej ją ukryć.</summary>
    public async Task<CalendarResult> DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.CalendarEvents.Where(x => x.Id == id).ExecuteDeleteAsync(ct) > 0
            ? new CalendarResult(true, id)
            : new CalendarResult(false, id, "Nie ma takiej daty.");
    }

    private static string? Validate(CalendarInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Title)) return "Podaj, co się dzieje tego dnia.";
        if (input.Title.Trim().Length > 300) return "Opis może mieć najwyżej 300 znaków.";
        if ((input.Note?.Trim().Length ?? 0) > 1000) return "Notatka może mieć najwyżej 1000 znaków.";
        if (input.Date.Year is < 2000 or > 2100) return "Niepoprawna data.";
        return null;
    }

    private static string? Clean(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();
}
