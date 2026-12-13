using System.Globalization;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Stores;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal static class RegionalSettings
{
    internal const string DefaultLocale = "en-US";
    private static readonly Dictionary<string, CultureInfo> cultures = CultureInfo.GetCultures(CultureTypes.AllCultures)
        .Where(culture => culture.Name.Length > 0)
        .DistinctBy(culture => culture.Name, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(culture => culture.Name, StringComparer.OrdinalIgnoreCase);

    internal static CultureInfo? Culture(string? value) => cultures.GetValueOrDefault(value?.Trim().Replace('_', '-') ?? string.Empty);

    internal static TimeZoneInfo? Zone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string id = value.Trim();
        if (id.Equals("UTC", StringComparison.OrdinalIgnoreCase)) return TimeZoneInfo.Utc;
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out string? iana)) id = iana;
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? zone) && zone.HasIanaId ? zone : null;
    }

    internal static string PersonalKey(string userId) => $"profile.time_zone.{userId}";
    internal static string EffectiveZone(IGatewaySettingsStore? settings, string? userId, string organizationZone)
    {
        string? personal;
        try { personal = string.IsNullOrWhiteSpace(userId) ? null : settings?.ReadSettingJson(PersonalKey(userId)); }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            personal = null;
        }
        return string.IsNullOrWhiteSpace(personal) ? organizationZone : personal;
    }

    internal static JsonObject Choices(DateTimeOffset now, string? currentZone = null)
    {
        var languages = new JsonObject();
        foreach (CultureInfo culture in cultures.Values.OrderBy(culture => culture.EnglishName, StringComparer.Ordinal))
            languages[culture.Name] = culture.EnglishName;
        var zones = new JsonObject();
        foreach (TimeZoneInfo candidate in TimeZoneInfo.GetSystemTimeZones().Append(TimeZoneInfo.Utc))
        {
            TimeZoneInfo? zone = Zone(candidate.Id);
            if (zone is not null)
                zones[zone.Id] = FormattableString.Invariant($"{zone.Id} (UTC{TimeZoneInfo.ConvertTime(now, zone):zzz})");
        }
        if (Zone(currentZone) is TimeZoneInfo current)
            zones[currentZone!] = FormattableString.Invariant($"{current.Id} (UTC{TimeZoneInfo.ConvertTime(now, current):zzz})");
        return new JsonObject { ["languages"] = languages, ["zones"] = zones };
    }
}
