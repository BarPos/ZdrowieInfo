using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ZdrowieInfo.Server.Reports;

public static class ReportsServiceCollectionExtensions
{
    /// <summary>Raporty dzienne: generator (Claude albo przykładowy), walidacja, harmonogram.</summary>
    public static IServiceCollection AddReports(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ReportsOptions>().Bind(configuration.GetSection(ReportsOptions.Section));
        services.AddSingleton<ReportSettings>();
        services.AddSingleton<ClaudeReportGenerator>();
        services.AddSingleton<SampleReportGenerator>();
        services.AddSingleton<IReportGenerator>(sp =>
            string.Equals(sp.GetRequiredService<IOptions<ReportsOptions>>().Value.Generator, "Sample", StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<SampleReportGenerator>()
                : sp.GetRequiredService<ClaudeReportGenerator>());
        // Sprawdzanie podatności w internecie – tylko z Claude (generator przykładowy pracuje bez API).
        services.AddSingleton<ClaudeVulnerabilityResearcher>();
        services.AddSingleton<IVulnerabilityResearcher>(sp =>
            string.Equals(sp.GetRequiredService<IOptions<ReportsOptions>>().Value.Generator, "Sample", StringComparison.OrdinalIgnoreCase)
                ? new NoVulnerabilityResearcher()
                : sp.GetRequiredService<ClaudeVulnerabilityResearcher>());
        services.AddSingleton<Calendar.CalendarAdminService>();
        services.AddSingleton<Calendar.ClaudeCalendarExtractor>();
        services.AddSingleton<Calendar.ICalendarExtractor>(sp =>
            string.Equals(sp.GetRequiredService<IOptions<ReportsOptions>>().Value.Generator, "Sample", StringComparison.OrdinalIgnoreCase)
                ? new Calendar.SampleCalendarExtractor()
                : sp.GetRequiredService<Calendar.ClaudeCalendarExtractor>());
        services.AddSingleton<DailyReportService>();
        services.AddSingleton<ReportScheduler>();
        services.AddSingleton<ReportJobQueue>();
        services.AddHostedService(sp => sp.GetRequiredService<ReportJobQueue>());
        services.AddSingleton<Search.ReportSearch>();
        return services;
    }
}
