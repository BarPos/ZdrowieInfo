using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using ZdrowieInfo.Server.Accounts;
using ZdrowieInfo.Server.Data;

namespace ZdrowieInfo.Server.Calendar;

/// <summary>Ukrycie daty w kalendarzu przez administratora – zwykły formularz POST z tokenem antiforgery (bez JavaScriptu).</summary>
public static partial class CalendarEndpoints
{
    [GeneratedRegex(@"^\d{4}-\d{2}$")]
    private static partial Regex Month();

    public static IEndpointRouteBuilder MapCalendarActions(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/kalendarz/{id:long}/ukryj", async (long id, HttpContext http, IAntiforgery antiforgery,
                IDbContextFactory<ZdrowieInfoDbContext> dbFactory, TimeProvider time, CancellationToken ct) =>
            {
                if (!await antiforgery.IsRequestValidAsync(http)) return Results.BadRequest("Formularz wygasł – odśwież stronę i spróbuj ponownie.");
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var hidden = await CalendarStore.DismissAsync(db, id, http.User.Identity?.Name ?? "", time.GetUtcNow(), ct);
                var month = http.Request.Form["miesiac"].ToString();
                var back = Month().IsMatch(month) ? $"/kalendarz?miesiac={month}" : "/kalendarz";
                return hidden ? Results.Redirect(back + (back.Contains('?') ? "&" : "?") + "ukryto=1") : Results.NotFound();
            })
            .RequireAuthorization(AppRoles.AdminPolicy);
        return endpoints;
    }
}
