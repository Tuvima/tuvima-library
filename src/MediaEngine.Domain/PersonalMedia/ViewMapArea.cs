using System.Globalization;

namespace MediaEngine.Domain.PersonalMedia;

/// <summary>Portable map selection. West greater than east spans the antimeridian.</summary>
public abstract record ViewMapArea
{
    public sealed record Bounds(double South, double West, double North, double East) : ViewMapArea;
    public sealed record Circle(double Latitude, double Longitude, double Kilometers) : ViewMapArea;

    public static ViewMapArea Parse(string value)
    {
        if (value.Length <= 128)
        {
            var numbers = value.Split(',').Select(part => double.TryParse(part,
                NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : double.NaN).ToArray();
            if (numbers is [var lat, var lon, var radius] && LatitudeValid(lat) && LongitudeValid(lon)
                && radius is > 0 and <= 20040)
            {
                return new Circle(lat, lon, radius);
            }

            if (numbers is [var south, var west, var north, var east] && LatitudeValid(south)
                && LatitudeValid(north) && south < north && LongitudeValid(west) && LongitudeValid(east) && west != east)
            {
                return new Bounds(south, west, north, east);
            }
        }

        throw new ArgumentException("Use latitude, longitude, radius in km or south, west, north, east.", nameof(value));
    }

    private static bool LatitudeValid(double value) => value is >= -90 and <= 90;
    private static bool LongitudeValid(double value) => value is >= -180 and <= 180;
}
