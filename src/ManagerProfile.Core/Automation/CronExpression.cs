namespace ManagerProfile.Core.Automation;

/// <summary>
/// Pure C# 5-field standard Cron expression parser (<c>minute hour day-of-month month day-of-week</c>).
/// Supports <c>*</c>, <c>*/n</c>, <c>a-b</c>, <c>a-b/n</c>, <c>a,b</c>, and Sunday as <c>0</c> or <c>7</c>.
/// </summary>
public sealed class CronExpression
{
    private readonly CronField _minutes;
    private readonly CronField _hours;
    private readonly CronField _daysOfMonth;
    private readonly CronField _months;
    private readonly CronField _daysOfWeek;

    private CronExpression(
        string raw,
        CronField minutes,
        CronField hours,
        CronField daysOfMonth,
        CronField months,
        CronField daysOfWeek)
    {
        Expression = raw;
        _minutes = minutes;
        _hours = hours;
        _daysOfMonth = daysOfMonth;
        _months = months;
        _daysOfWeek = daysOfWeek;
    }

    public string Expression { get; }

    public static CronExpression Parse(string expression)
    {
        if (!TryParse(expression, out var parsed, out var error))
        {
            throw new FormatException(error);
        }

        return parsed!;
    }

    public static bool TryParse(string? expression, out CronExpression? result, out string? error)
    {
        result = null;
        error = null;

        if (string.IsNullOrWhiteSpace(expression))
        {
            error = "Cron expression cannot be empty.";
            return false;
        }

        var normalized = expression.Trim();
        var fields = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5)
        {
            error = $"Cron expression must have exactly 5 fields (minute hour dom month dow), got {fields.Length}.";
            return false;
        }

        if (!CronField.TryParse(fields[0], 0, 59, isDayOfWeek: false, out var minutes, out error))
        {
            error = $"Invalid minute field '{fields[0]}': {error}";
            return false;
        }

        if (!CronField.TryParse(fields[1], 0, 23, isDayOfWeek: false, out var hours, out error))
        {
            error = $"Invalid hour field '{fields[1]}': {error}";
            return false;
        }

        if (!CronField.TryParse(fields[2], 1, 31, isDayOfWeek: false, out var dom, out error))
        {
            error = $"Invalid day-of-month field '{fields[2]}': {error}";
            return false;
        }

        if (!CronField.TryParse(fields[3], 1, 12, isDayOfWeek: false, out var months, out error))
        {
            error = $"Invalid month field '{fields[3]}': {error}";
            return false;
        }

        if (!CronField.TryParse(fields[4], 0, 7, isDayOfWeek: true, out var dow, out error))
        {
            error = $"Invalid day-of-week field '{fields[4]}': {error}";
            return false;
        }

        result = new CronExpression(string.Join(' ', fields), minutes!, hours!, dom!, months!, dow!);
        return true;
    }

    public bool Matches(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        if (!_minutes.Matches(utc.Minute) || !_hours.Matches(utc.Hour) || !_months.Matches(utc.Month))
        {
            return false;
        }

        var domMatch = _daysOfMonth.Matches(utc.Day);
        var dowMatch = _daysOfWeek.Matches((int)utc.DayOfWeek);

        // Standard Vixie cron semantics: when both DOM and DOW are restricted, either matching triggers the job.
        if (!_daysOfMonth.IsWildcard && !_daysOfWeek.IsWildcard)
        {
            return domMatch || dowMatch;
        }

        return domMatch && dowMatch;
    }

    public DateTimeOffset? GetNextOccurrence(DateTimeOffset afterUtc, int maxLookaheadYears = 4)
    {
        var utc = afterUtc.ToUniversalTime();
        var candidate = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, TimeSpan.Zero)
            .AddMinutes(1);
        var limit = candidate.AddYears(Math.Max(1, maxLookaheadYears));

        while (candidate <= limit)
        {
            if (!_months.Matches(candidate.Month))
            {
                candidate = new DateTimeOffset(candidate.Year, candidate.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
                continue;
            }

            var domMatch = _daysOfMonth.Matches(candidate.Day);
            var dowMatch = _daysOfWeek.Matches((int)candidate.DayOfWeek);
            var dayMatches = !_daysOfMonth.IsWildcard && !_daysOfWeek.IsWildcard
                ? domMatch || dowMatch
                : domMatch && dowMatch;

            if (!dayMatches)
            {
                candidate = new DateTimeOffset(candidate.Year, candidate.Month, candidate.Day, 0, 0, 0, TimeSpan.Zero).AddDays(1);
                continue;
            }

            if (!_hours.Matches(candidate.Hour))
            {
                candidate = new DateTimeOffset(candidate.Year, candidate.Month, candidate.Day, candidate.Hour, 0, 0, TimeSpan.Zero).AddHours(1);
                continue;
            }

            if (!_minutes.Matches(candidate.Minute))
            {
                candidate = candidate.AddMinutes(1);
                continue;
            }

            return candidate;
        }

        return null;
    }

    public override string ToString() => Expression;

    private sealed class CronField
    {
        private readonly bool[] _allowed;

        private CronField(bool[] allowed, bool isWildcard)
        {
            _allowed = allowed;
            IsWildcard = isWildcard;
        }

        public bool IsWildcard { get; }

        public bool Matches(int value) => value >= 0 && value < _allowed.Length && _allowed[value];

        public static bool TryParse(
            string token,
            int min,
            int max,
            bool isDayOfWeek,
            out CronField? field,
            out string? error)
        {
            field = null;
            error = null;

            if (string.IsNullOrWhiteSpace(token))
            {
                error = "Field is empty.";
                return false;
            }

            var allowed = new bool[isDayOfWeek ? 7 : max + 1];
            var isWildcard = token == "*";

            var parts = token.Split(',');
            foreach (var rawPart in parts)
            {
                if (string.IsNullOrEmpty(rawPart))
                {
                    error = "Empty list item.";
                    return false;
                }

                var stepParts = rawPart.Split('/');
                if (stepParts.Length > 2)
                {
                    error = $"Too many '/' separators in '{rawPart}'.";
                    return false;
                }

                var step = 1;
                if (stepParts.Length == 2)
                {
                    if (!int.TryParse(stepParts[1], out step) || step <= 0)
                    {
                        error = $"Step value '{stepParts[1]}' must be a positive integer.";
                        return false;
                    }
                }

                var rangePart = stepParts[0];
                int start;
                int end;

                if (rangePart == "*")
                {
                    start = min;
                    end = isDayOfWeek ? 6 : max;
                }
                else
                {
                    var dashParts = rangePart.Split('-');
                    if (dashParts.Length == 1)
                    {
                        if (!int.TryParse(dashParts[0], out start) || start < min || start > max)
                        {
                            error = $"Value '{dashParts[0]}' is outside allowed range {min}-{max}.";
                            return false;
                        }

                        // Single value with step (e.g., 5/15) runs from start to max per Vixie cron.
                        end = stepParts.Length == 2 ? (isDayOfWeek ? 6 : max) : start;
                    }
                    else if (dashParts.Length == 2)
                    {
                        if (!int.TryParse(dashParts[0], out start) || start < min || start > max)
                        {
                            error = $"Range start '{dashParts[0]}' is outside allowed range {min}-{max}.";
                            return false;
                        }

                        if (!int.TryParse(dashParts[1], out end) || end < min || end > max)
                        {
                            error = $"Range end '{dashParts[1]}' is outside allowed range {min}-{max}.";
                            return false;
                        }

                        if (start > end)
                        {
                            error = $"Range start ({start}) cannot exceed end ({end}).";
                            return false;
                        }
                    }
                    else
                    {
                        error = $"Invalid range syntax '{rangePart}'.";
                        return false;
                    }
                }

                for (var value = start; value <= end; value += step)
                {
                    var index = isDayOfWeek && value == 7 ? 0 : value;
                    allowed[index] = true;
                }
            }

            if (!allowed.Any(v => v))
            {
                error = "Field matched no valid values.";
                return false;
            }

            field = new CronField(allowed, isWildcard);
            return true;
        }
    }
}
