using System.Data;

namespace MediaEngine.Storage.ReadServices;

/// <summary>Reads a column of a data record as the value the read blueprints hand on, treating a missing value as null.</summary>
internal static class DataRecordReader
{
    public static string? ReadString(IDataRecord reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static double? ReadDouble(IDataRecord reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var value = reader.GetValue(ordinal);
        return value switch
        {
            double number => number,
            float number => number,
            int number => number,
            long number => number,
            string raw when double.TryParse(raw, out var parsed) => parsed,
            _ => null,
        };
    }

    public static DateTimeOffset? ReadDateTimeOffset(IDataRecord reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var raw = reader.GetValue(ordinal)?.ToString();
        return DateTimeOffset.TryParse(raw, out var parsed) ? parsed : null;
    }
}
