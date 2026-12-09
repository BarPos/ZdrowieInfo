using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ZdrowieInfo.Server.Calendar;
using ZdrowieInfo.Server.Data;
using ZdrowieInfo.Server.Reports;
using ZdrowieInfo.Server.Tests.Infrastructure;

namespace ZdrowieInfo.Server.Tests.Calendar;

/// <summary>Kalendarz: daty z analizy raportu i z ponownej analizy, właściciel – wpis, ukrywanie, strony.</summary>
public class CalendarTests(PostgresFixture postgres)
{
    private static readonly DateOnly Day = new(2026, 11, 18);
    private const string XmlText = "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r. Wcześniejsza wersja będzie przyjmowana do 31 grudnia 2026 r.";

    private sealed class FakeExtractor : ICalendarExtractor
    {
        public Func<CalendarRequest, CalendarExtraction> Reply { get; set; } = _ => new CalendarExtraction([], null);
        public int Calls { get; private set; }

        public Task<CalendarExtraction> ExtractAsync(CalendarRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Reply(request));
        }
    }

    private static async Task<(AppFactory App, ScriptedGenerator Generator, FakeExtractor Extractor)> StartAsync(PostgresFixture postgres)
    {
        var generator = new ScriptedGenerator();
        var extractor = new FakeExtractor();
        var app = await AppFactory.CreateAsync(postgres, services: s =>
        {
            s.AddSingleton<IReportGenerator>(generator);
            s.AddSingleton<ICalendarExtractor>(extractor);
        });
        return (app, generator, extractor);
    }

    private static CalendarDto Event(string itemId, string date, string title, string quote) =>
        new() { Date = date, Title = title, ItemId = itemId, Quote = quote };

    private static ReportDocument Document(string itemId, params CalendarDto[] calendar) => new()
    {
        Title = "Raport dla przychodni – 18.11.2026 (czytany 19.11.2026)",
        Summary = "Zmiana formatu XML.",
        Findings = [new FindingDto { Importance = "wysoka", Category = "sprawozdawczość", Headline = "Nowy format XML CZPR", Body = "Od 1 stycznia.", Citations = [new CitationDto { ItemId = itemId, Quote = "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r." }] }],
        Calendar = [.. calendar],
    };

    private static async Task<List<CalendarEvent>> EventsAsync(AppFactory app)
    {
        await using var db = await app.DbAsync();
        return await db.CalendarEvents.AsNoTracking().OrderBy(e => e.Date).ToListAsync();
    }

    [Fact]
    public async Task Report_adds_checked_dates_and_drops_fabricated_ones_without_a_retry()
    {
        var (app, generator, _) = await StartAsync(postgres);
        await using var _ = app;
        var item = await app.AddItemAsync("nfz-walidacje", "Nowy format XML CZPR", "https://www.nfz.gov.pl/xml,1.html", XmlText, Day);
        generator.Replies.Enqueue(r => ScriptedGenerator.Result(Document(r.Items[0].Id,
            Event(r.Items[0].Id, "2027-01-01", "Nowy format XML CZPR obowiązkowy", "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r."),
            Event(r.Items[0].Id, "2027-02-01", "Zmyślona data", "Od 1 lutego wszystko się zmienia."),
            Event(r.Items[0].Id, "2025-01-01", "Data z przeszłości", "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r."),
            Event("999", "2027-03-01", "Nieznany wpis", "x"))));

        var result = await app.Services.GetRequiredService<DailyReportService>().GenerateAsync(Day);

        Assert.Single(generator.Requests); // pominięte daty nie wywołują poprawki raportu
        await using var db = await app.DbAsync();
        var report = await db.Reports.AsNoTracking().SingleAsync(r => r.Id == result.ReportId);
        Assert.Equal(ReportStatus.Ready, report.Status);
        Assert.Equal("Raport dla przychodni – 18.11.2026", report.Title); // bez „(czytany …)”
        Assert.Equal(3, report.ValidationIssues.Count(i => i.StartsWith("Kalendarz: pominięto")));
        var saved = Assert.Single(await EventsAsync(app));
        Assert.Equal((new DateOnly(2027, 1, 1), item.Id, report.Id, CalendarOrigin.Report), (saved.Date, saved.SourceItemId, saved.ReportId, saved.Origin));
    }

    [Fact]
    public async Task Reanalysis_replaces_the_entrys_dates_keeps_them_on_failure_and_adds_cost()
    {
        var (app, generator, extractor) = await StartAsync(postgres);
        await using var _ = app;
        await app.AddItemAsync("nfz-walidacje", "Nowy format XML CZPR", "https://www.nfz.gov.pl/xml,1.html", XmlText, Day);
        generator.Replies.Enqueue(r => ScriptedGenerator.Result(Document(r.Items[0].Id,
            Event(r.Items[0].Id, "2027-01-01", "Nowy format XML CZPR obowiązkowy", "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r."))));
        var service = app.Services.GetRequiredService<DailyReportService>();
        await service.GenerateAsync(Day);

        // Ta sama data jeszcze raz (np. raport okresowy z tym wpisem) – nadal jedna data.
        extractor.Reply = r => new CalendarExtraction([Event(r.Items[0].Id, "2027-01-01", "Nowy format XML CZPR obowiązkowy", "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r.")],
            new AiUsage(1000, 100, 0, 0, 1));
        Assert.True((await service.ExtractCalendarAsync(ReportKey.Daily(Day))).Ok);
        var single = Assert.Single(await EventsAsync(app));
        Assert.Equal(CalendarOrigin.Extraction, single.Origin);

        // Inna data z tego samego wpisu zastępuje poprzednią.
        extractor.Reply = r => new CalendarExtraction([Event(r.Items[0].Id, "2026-12-31", "Koniec przyjmowania starej wersji XML", "Wcześniejsza wersja będzie przyjmowana do 31 grudnia 2026 r.")], null);
        var changed = await service.ExtractCalendarAsync(ReportKey.Daily(Day));
        Assert.Equal(1, changed.Added);
        Assert.Equal(new DateOnly(2026, 12, 31), Assert.Single(await EventsAsync(app)).Date);

        // Błąd analizy – kalendarz bez zmian.
        extractor.Reply = _ => throw new ReportGenerationException("błąd serwera Claude API", transient: true);
        var failed = await service.ExtractCalendarAsync(ReportKey.Daily(Day));
        Assert.False(failed.Ok);
        Assert.Equal(new DateOnly(2026, 12, 31), Assert.Single(await EventsAsync(app)).Date);

        await using var db = await app.DbAsync();
        var usage = (await db.Reports.AsNoTracking().SingleAsync()).AiUsage!;
        Assert.Equal(1000 + 1000, usage.InputTokens); // raport + pierwsza ponowna analiza
        Assert.False((await service.ExtractCalendarAsync(ReportKey.Daily(Day.AddDays(-30)))).Ok); // nie ma takiego raportu
    }

    [Fact]
    public async Task Readers_see_the_calendar_and_todays_dates_in_the_report_admins_hide_dates_for_good()
    {
        var (app, generator, extractor) = await StartAsync(postgres);
        await using var _ = app;
        // Data z wcześniejszego raportu (18.11) wypada w dniu czytania późniejszego raportu (19.11 → czytany 20.11).
        await app.AddItemAsync("nfz-walidacje", "Przerwa w systemie", "https://www.nfz.gov.pl/przerwa,1.html", "Przerwa techniczna w systemie SZOI nastąpi 20.11.2026 w godzinach nocnych.", Day);
        generator.Replies.Enqueue(r => ScriptedGenerator.Result(new ReportDocument
        {
            Title = "Raport 18.11", Summary = "Przerwa w SZOI.",
            Findings = [new FindingDto { Importance = "wysoka", Category = "awaria", Headline = "Przerwa w SZOI", Body = "W nocy.",
                Citations = [new CitationDto { ItemId = r.Items[0].Id, Quote = "Przerwa techniczna w systemie SZOI nastąpi 20.11.2026 w godzinach nocnych." }] }],
            Calendar = [Event(r.Items[0].Id, "2026-11-20", "Przerwa w SZOI", "Przerwa techniczna w systemie SZOI nastąpi 20.11.2026 w godzinach nocnych.")],
        }));
        var service = app.Services.GetRequiredService<DailyReportService>();
        await service.GenerateAsync(Day);
        await app.AddItemAsync("ezdrowie-podmioty", "Inny komunikat", "https://ezdrowie.gov.pl/inny", "Bez dat.", Day.AddDays(1));
        generator.Replies.Enqueue(r => ScriptedGenerator.Result(new ReportDocument { Title = "Raport 19.11", Summary = "S.", Ignored = [new IgnoredDto { ItemId = r.Items[0].Id, Reason = "test" }] }));
        await service.GenerateAsync(Day.AddDays(1));

        var reader = await app.SignedInBrowserAsync(ZdrowieInfo.Server.Data.UserRole.User, "czytelnik");
        var report = await (await reader.GetAsync("/raporty/2026-11-19")).Content.ReadAsStringAsync();
        Assert.Contains("Kalendarz", report);
        Assert.Contains("dziś, 20.11", report);
        Assert.Contains("Przerwa w SZOI", report);

        var calendar = await (await reader.GetAsync("/kalendarz?miesiac=2026-11")).Content.ReadAsStringAsync();
        Assert.Contains("Przerwa w SZOI", calendar);
        Assert.Contains("Przerwa techniczna w systemie SZOI nastąpi 20.11.2026", calendar);
        Assert.DoesNotContain("/ukryj", calendar); // czytelnik nie ukrywa dat

        var id = (await EventsAsync(app)).Single().Id;
        var denied = await reader.PostAsync($"/kalendarz/{id}/ukryj", new FormUrlEncodedContent([]));
        Assert.Contains("/Account/AccessDenied", denied.RedirectPath());
        Assert.False((await EventsAsync(app)).Single().Dismissed);

        var admin = await app.SignedInBrowserAsync();
        var hide = await admin.SubmitActionAsync("/kalendarz?miesiac=2026-11", $"kalendarz/{id}/ukryj");
        Assert.Equal("/kalendarz?miesiac=2026-11&ukryto=1", hide.RedirectPath());
        Assert.True((await EventsAsync(app)).Single().Dismissed);
        Assert.DoesNotContain("Przerwa w SZOI", await (await reader.GetAsync("/kalendarz?miesiac=2026-11")).Content.ReadAsStringAsync());

        // Ponowna analiza nie przywraca ukrytej daty.
        extractor.Reply = r => new CalendarExtraction([Event(r.Items[0].Id, "2026-11-20", "Przerwa w SZOI", "Przerwa techniczna w systemie SZOI nastąpi 20.11.2026 w godzinach nocnych.")], null);
        Assert.Equal(0, (await service.ExtractCalendarAsync(ReportKey.Daily(Day))).Added);
        Assert.True((await EventsAsync(app)).All(e => e.Dismissed));
    }

    [Fact]
    public async Task Admin_adds_edits_hides_restores_and_deletes_dates_and_edited_ones_survive_reanalysis()
    {
        var (app, generator, extractor) = await StartAsync(postgres);
        await using var _ = app;
        var admin = app.Services.GetRequiredService<CalendarAdminService>();
        await app.AddItemAsync("nfz-walidacje", "Nowy format XML CZPR", "https://www.nfz.gov.pl/xml,1.html", XmlText, Day);
        generator.Replies.Enqueue(r => ScriptedGenerator.Result(Document(r.Items[0].Id,
            Event(r.Items[0].Id, "2027-01-01", "Nowy format XML CZPR obowiązkowy", "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r."))));
        var service = app.Services.GetRequiredService<DailyReportService>();
        await service.GenerateAsync(Day);
        var fromAnalysis = Assert.Single(await EventsAsync(app));

        // Ręczna data (bez komunikatu) – widoczna w raporcie na dzień czytania i w kalendarzu.
        Assert.False((await admin.AddAsync(new CalendarInput(Day.AddDays(1), " ", null), "admin")).Ok);
        var manual = await admin.AddAsync(new CalendarInput(Day.AddDays(1), "Szkolenie z nowego formatu XML", "Sala 2, godz. 10"), "admin");
        Assert.True(manual.Ok);
        var reader = await app.SignedInBrowserAsync(ZdrowieInfo.Server.Data.UserRole.User, "czytelnik");
        var report = await (await reader.GetAsync("/raporty/2026-11-18")).Content.ReadAsStringAsync();
        Assert.Contains("dziś, 19.11", report);
        Assert.Contains("Szkolenie z nowego formatu XML", report);
        var calendar = await (await reader.GetAsync("/kalendarz?miesiac=2026-11")).Content.ReadAsStringAsync();
        Assert.Contains("Sala 2, godz. 10", calendar);
        Assert.Contains("dodane ręcznie", calendar);

        // Poprawiona data z analizy staje się ręczna – ponowna analiza jej nie zmienia ani nie dubluje.
        Assert.True((await admin.UpdateAsync(fromAnalysis.Id, new CalendarInput(new DateOnly(2027, 1, 4), "XML CZPR – nowy format od 4.01", null), "admin")).Ok);
        extractor.Reply = r => new CalendarExtraction([Event(r.Items[0].Id, "2027-01-04", "Inny opis", "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r.")], null);
        await service.ExtractCalendarAsync(ReportKey.Daily(Day));
        var edited = (await EventsAsync(app)).Where(e => e.SourceItemId != null).ToList();
        Assert.Equal(("XML CZPR – nowy format od 4.01", CalendarOrigin.Manual), (Assert.Single(edited).Title, edited[0].Origin));

        // Ukrycie, przywrócenie, usunięcie.
        Assert.True((await admin.SetHiddenAsync(manual.Id!.Value, true, "admin")).Ok);
        Assert.DoesNotContain("Szkolenie z nowego formatu XML", await (await reader.GetAsync("/kalendarz?miesiac=2026-11")).Content.ReadAsStringAsync());
        Assert.False((await admin.SetHiddenAsync(manual.Id.Value, true, "admin")).Ok);
        Assert.True((await admin.SetHiddenAsync(manual.Id.Value, false, "admin")).Ok);
        Assert.Contains("Szkolenie z nowego formatu XML", await (await reader.GetAsync("/kalendarz?miesiac=2026-11")).Content.ReadAsStringAsync());
        Assert.True((await admin.DeleteAsync(manual.Id.Value)).Ok);
        Assert.False((await admin.DeleteAsync(manual.Id.Value)).Ok);
        Assert.Single(await EventsAsync(app));

        // Panel kalendarza tylko dla administratora.
        Assert.Contains("/Account/AccessDenied", (await reader.GetAsync("/panel/kalendarz")).RedirectPath());
    }

    [Fact]
    public async Task Dates_follow_the_clinic_profile_like_the_report_ignored_entries_give_no_dates()
    {
        var (app, generator, extractor) = await StartAsync(postgres);
        await using var _ = app;
        await app.Services.GetRequiredService<ReportSettings>().SetProfileAsync(new ClinicProfile { Services = ["POZ"], Systems = "mMedica 10.2\nFortiGate 60F" });
        await app.AddItemAsync("nfz-walidacje", "Nowy format XML CZPR", "https://www.nfz.gov.pl/xml,1.html", XmlText, Day);
        await app.AddItemAsync("mz-komunikaty", "Apteki – nowy termin", "https://www.gov.pl/web/zdrowie/apteki", "Apteki muszą wdrożyć zmianę do 15.01.2027.", Day);
        generator.Replies.Enqueue(r =>
        {
            var xml = r.Items.Single(i => i.Title.Contains("XML"));
            var pharmacy = r.Items.Single(i => i.Title.Contains("Apteki"));
            return ScriptedGenerator.Result(Document(xml.Id,
                    Event(xml.Id, "2027-01-01", "Nowy format XML CZPR obowiązkowy", "Nowy format komunikatu XML CZPR obowiązuje od 1 stycznia 2027 r."),
                    Event(pharmacy.Id, "2027-01-15", "Termin dla aptek", "Apteki muszą wdrożyć zmianę do 15.01.2027.")) with
                { Ignored = [new IgnoredDto { ItemId = pharmacy.Id, Reason = "dotyczy aptek" }] });
        });
        var service = app.Services.GetRequiredService<DailyReportService>();
        var result = await service.GenerateAsync(Day);

        // Raport: data z wpisu pominiętego jako nieistotny odpada (z uwagą), raport bez poprawki.
        Assert.Single(generator.Requests);
        Assert.Contains("<profil_przychodni>", ReportComposer.BuildUserMessage(generator.Requests[0]));
        Assert.Equal(new DateOnly(2027, 1, 1), Assert.Single(await EventsAsync(app)).Date);
        await using (var db = await app.DbAsync())
            Assert.Contains((await db.Reports.AsNoTracking().SingleAsync(r => r.Id == result.ReportId)).ValidationIssues, i => i.Contains("nieistotny dla przychodni"));

        // Ponowna analiza: tylko wpisy istotne dla przychodni, z jej profilem.
        CalendarRequest? seen = null;
        extractor.Reply = r => { seen = r; return new CalendarExtraction([], null); };
        await service.ExtractCalendarAsync(ReportKey.Daily(Day));
        Assert.Equal(["Nowy format XML CZPR"], seen!.Items.Select(i => i.Title));
        Assert.Contains("mMedica", seen.Profile.Systems);
        var message = ClaudeCalendarExtractor.BuildUserMessage(seen);
        Assert.Contains("<profil_przychodni>", message);
        Assert.Contains("FortiGate 60F", message);
        Assert.DoesNotContain("Apteki", message);
    }

    [Fact]
    public void Older_report_bodies_without_calendar_load_and_titles_lose_the_reading_day()
    {
        var body = ReportJson.Parse("""{"title":"Raport","summary":"S.","findings":[],"ignored":[]}""");
        Assert.Empty(body.Calendar);
        Assert.Contains("calendar", ReportJson.Schema()["required"].EnumerateArray().Select(e => e.GetString()));

        Assert.Equal("Raport dla przychodni – 08.12.2026", DailyReportService.CleanTitle("Raport dla przychodni – 08.12.2026 (czytany 09.12.2026)"));
        Assert.Equal("Raport dla przychodni – 08.12.2026", DailyReportService.CleanTitle("Raport dla przychodni – 08.12.2026 [czytana 9.12]"));
        Assert.Equal("Raport (wersja 2)", DailyReportService.CleanTitle("Raport (wersja 2)"));
    }

    [Fact]
    public void Extractor_response_and_sample_dates_parse()
    {
        var parsed = ClaudeCalendarExtractor.Parse("""{"calendar":[{"date":"2027-01-01","title":"Zmiana","item_id":"5","quote":"od 1 stycznia 2027"}]}""");
        Assert.Equal(("2027-01-01", "5"), (parsed[0].Date, parsed[0].ItemId));
        Assert.Throws<ReportGenerationException>(() => ClaudeCalendarExtractor.Parse("{\"calendar\":[{\"date\":"));

        var item = new ReportInputItem("7", [7], ["NFZ"], "Zmiana", "https://x", new DateOnly(2026, 12, 9), "nowy wpis", null,
            "Zmiana obowiązuje od 1 stycznia. Opublikowano 9.12.2026. Termin sprawozdania: 15.02.2027.", false);
        var found = SampleCalendar.Find([item]);
        Assert.Equal(["2027-01-01", "2027-02-15"], found.Select(f => f.Date)); // bez roku → najbliższy po publikacji; data publikacji pominięta
        Assert.All(found, f => Assert.True(ReportValidator.IsVerbatim(f.Quote, item.QuotableText)));
    }
}
