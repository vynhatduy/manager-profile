using System.Globalization;
using Microsoft.Data.Sqlite;

namespace ManagerProfile.Infrastructure.Data;

internal static class SqliteValueHelper
{
    public static string ToGuidString(Guid value) => value.ToString("D");

    public static Guid ParseGuid(string value) => Guid.Parse(value);

    public static object ToNullableGuidParam(Guid? value) =>
        value.HasValue ? value.Value.ToString("D") : DBNull.Value;

    public static Guid? GetNullableGuid(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Guid.Parse(reader.GetString(ordinal));

    public static string ToIsoUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static object ToNullableIsoUtcParam(DateTimeOffset? value) =>
        value.HasValue ? ToIsoUtc(value.Value) : DBNull.Value;

    public static DateTimeOffset ParseIsoUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public static DateTimeOffset? GetNullableIsoUtc(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ParseIsoUtc(reader.GetString(ordinal));

    public static object ToNullableParam(string? value) =>
        value is null ? DBNull.Value : value;

    public static string? GetNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static object ToNullableIntParam(int? value) =>
        value.HasValue ? value.Value : DBNull.Value;

    public static int? GetNullableInt(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    public static TEnum ParseEnum<TEnum>(string value, string columnName)
        where TEnum : struct, Enum
    {
        if (Enum.TryParse<TEnum>(value, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Invalid value '{value}' for enum column '{columnName}' ({typeof(TEnum).Name}).");
    }

    public static string EscapeLikePattern(string input) =>
        input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
