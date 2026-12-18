using Dapper;
using MediaEngine.Domain.PersonalMedia;

namespace MediaEngine.Storage;

internal static class ViewMapAreaSql
{
    public const string Mapped = "lm.latitude BETWEEN -90 AND 90 AND lm.longitude BETWEEN -180 AND 180";

    public const string Spot = "LOWER(COALESCE(NULLIF(TRIM(lm.location_name), ''), 'location')) || '@' || printf('%.1f,%.1f', ROUND(lm.latitude, 1), ROUND(lm.longitude, 1))";

    public static string Search(string parameter) => $"""
        (instr(lower(lm.location_name), lower({parameter})) > 0
            OR instr(lower(lm.location_city), lower({parameter})) > 0
            OR instr(lower(lm.location_region), lower({parameter})) > 0
            OR instr(lower(lm.location_country), lower({parameter})) > 0
            OR lower(lm.location_country_code) = lower({parameter})
            OR instr(printf('%.3f,%.3f', ROUND(lm.latitude, 3), ROUND(lm.longitude, 3)), {parameter}) > 0)
        """;

    public static string Filter(string? area, DynamicParameters parameters)
    {
        if (area is null)
        {
            return "1 = 1";
        }

        var index = 0;
        return Predicate(area, value =>
        {
            var name = $"Area{index++}";
            parameters.Add(name, value);
            return $"@{name}";
        });
    }

    // The Atlas, its paged photo panel and Smart Galleries use the same point-level filter.
    public static string Predicate(string area, Func<double, string> bind)
    {
        var selection = ViewMapArea.Parse(area);
        if (selection is ViewMapArea.Bounds box)
        {
            var join = box.West > box.East ? "OR" : "AND";
            return $"({Mapped} AND lm.latitude BETWEEN {bind(box.South)} AND {bind(box.North)} AND (lm.longitude >= {bind(box.West)} {join} lm.longitude <= {bind(box.East)}))";
        }

        var circle = (ViewMapArea.Circle)selection;
        const double earthRadiusKm = 6371.0088;
        var angle = Math.Min(Math.PI, circle.Kilometers / earthRadiusKm);
        var degrees = angle * 180 / Math.PI;
        // Compare unit vectors without acos, with an inexpensive latitude prefilter.
        var latitude = circle.Latitude * Math.PI / 180;
        return $"""
            ({Mapped} AND lm.latitude BETWEEN {bind(circle.Latitude - degrees)} AND {bind(circle.Latitude + degrees)}
                AND sin(radians(lm.latitude)) * {bind(Math.Sin(latitude))}
                  + cos(radians(lm.latitude)) * {bind(Math.Cos(latitude))}
                  * cos(radians(lm.longitude - {bind(circle.Longitude)})) >= {bind(Math.Cos(angle))})
            """;
    }
}
