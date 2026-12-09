namespace ZdrowieInfo.Server.Calendar;

public enum CalendarOrigin
{
    /// <summary>Z analizy przy przygotowaniu raportu.</summary>
    Report = 0,
    /// <summary>Z ponownej analizy gotowego raportu (panel).</summary>
    Extraction = 1,
}

/// <summary>
/// Data w kalendarzu (tabela <c>calendar_events</c>): istotna rzecz w danym dniu (np. zmiana od 1 stycznia), wyciągnięta
/// przez analizę z wpisu źródłowego. Właścicielem jest wpis – ten sam wpis w raporcie dziennym i okresowym to jedna data,
/// a najnowsza analiza wpisu zastępuje jego daty. Raport to tylko pochodzenie.
/// </summary>
public sealed class CalendarEvent
{
    public long Id { get; set; }
    public DateOnly Date { get; set; }
    public required string Title { get; set; }

    /// <summary>Dosłowny fragment wpisu, z którego wynika data (sprawdzany jak cytaty raportu).</summary>
    public required string Quote { get; set; }

    public long SourceItemId { get; set; }

    /// <summary>Raport, którego analiza dodała datę (null po usunięciu raportu – data zostaje).</summary>
    public long? ReportId { get; set; }

    public CalendarOrigin Origin { get; set; }

    /// <summary>Ukryta przez administratora. Zostaje w bazie, żeby kolejna analiza tego wpisu nie dodała jej z powrotem.</summary>
    public bool Dismissed { get; set; }
    public string? DismissedBy { get; set; }
    public DateTimeOffset? DismissedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Data sprawdzona, gotowa do zapisu (z której wpis – <see cref="SourceItemId"/>).</summary>
public sealed record NewCalendarEvent(DateOnly Date, string Title, string Quote, long SourceItemId);
