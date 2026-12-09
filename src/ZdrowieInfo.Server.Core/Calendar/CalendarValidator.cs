using System.Globalization;
using ZdrowieInfo.Server.Reports;

namespace ZdrowieInfo.Server.Calendar;

public sealed record CalendarValidation(IReadOnlyList<NewCalendarEvent> Events, IReadOnlyList<string> Notes);

/// <summary>
/// Daty z analizy: poprawna data w rozsądnym oknie, tytuł, wpis z wejścia i dosłowny cytat z tego wpisu. Błędna data jest
/// pomijana z uwagą – nigdy nie jest błędem walidacji raportu (to wywołałoby płatną poprawkę i stan „do weryfikacji”).
/// </summary>
public static class CalendarValidator
{
    /// <summary>Najwięcej dat z jednej analizy.</summary>
    public const int MaxEvents = 30;

    /// <summary>Najdalsza data: tyle lat po dniu raportu (dalej to raczej pomyłka modelu niż termin).</summary>
    public const int MaxYearsAhead = 3;

    /// <param name="earliest">Najwcześniejsza dopuszczalna data – pierwszy dzień raportu (daty sprzed niego nie są „na przyszłość”).</param>
    /// <param name="ignored">Wpisy uznane w raporcie za nieistotne dla przychodni – ich daty też jej nie dotyczą.</param>
    public static CalendarValidation Validate(IEnumerable<CalendarDto>? calendar, IReadOnlyList<ReportInputItem> inputs, DateOnly earliest,
        IReadOnlyCollection<string>? ignored = null)
    {
        var events = new List<NewCalendarEvent>();
        var notes = new List<string>();
        var byId = inputs.ToDictionary(i => i.Id);
        var seen = new HashSet<(long, DateOnly, string)>();
        foreach (var dto in calendar ?? [])
        {
            var title = (dto.Title ?? "").Trim();
            if (!DateOnly.TryParseExact((dto.Date ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                notes.Add($"Kalendarz: pominięto „{Short(title)}” – niepoprawna data „{dto.Date}”.");
                continue;
            }
            if (date < earliest || date > earliest.AddYears(MaxYearsAhead))
            {
                notes.Add($"Kalendarz: pominięto „{Short(title)}” – data {date:dd.MM.yyyy} poza zakresem.");
                continue;
            }
            if (title.Length == 0 || title.Length > 300)
            {
                notes.Add($"Kalendarz: pominięto datę {date:dd.MM.yyyy} – brak albo za długi opis.");
                continue;
            }
            if (dto.ItemId is null || !byId.TryGetValue(dto.ItemId, out var item))
            {
                notes.Add($"Kalendarz: pominięto „{Short(title)}” – nieznany wpis {dto.ItemId}.");
                continue;
            }
            if (ignored is not null && ignored.Contains(item.Id))
            {
                notes.Add($"Kalendarz: pominięto „{Short(title)}” – wpis uznany w raporcie za nieistotny dla przychodni.");
                continue;
            }
            var quote = (dto.Quote ?? "").Trim();
            if (quote.Length == 0 || !ReportValidator.IsVerbatim(quote, item.QuotableText))
            {
                notes.Add($"Kalendarz: pominięto „{Short(title)}” – cytat nie występuje we wpisie.");
                continue;
            }
            var owner = item.SourceItemIds[0];
            if (!seen.Add((owner, date, title.ToLowerInvariant()))) continue;
            if (events.Count == MaxEvents)
            {
                notes.Add($"Kalendarz: więcej niż {MaxEvents} dat – pozostałe pominięte.");
                break;
            }
            events.Add(new NewCalendarEvent(date, title, quote.Length > 2000 ? quote[..2000] : quote, owner));
        }
        return new CalendarValidation(events, notes);
    }

    private static string Short(string text) => text.Length > 60 ? text[..60] + "…" : text;
}
