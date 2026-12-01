namespace SolventiusHarness.Core;

public sealed class CronExpression
{
    private static readonly (int Min, int Max)[] Ranges = [(0, 59), (0, 23), (1, 31), (1, 12), (0, 7)];

    private readonly bool[] _minutes = new bool[60];
    private readonly bool[] _hours = new bool[24];
    private readonly bool[] _days = new bool[32];
    private readonly bool[] _months = new bool[13];
    private readonly bool[] _weekdays = new bool[7];
    private bool _anyDay;
    private bool _anyWeekday;

    public string Text { get; }

    private CronExpression(string text)
    {
        Text = text;
    }

    public static CronExpression? Parse(string text, out string? error)
    {
        var fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (fields.Length != 5)
        {
            error = "a cron expression has 5 fields: minute hour day month weekday (for example \"0 9 * * 1-5\")";
            return null;
        }
        var cron = new CronExpression(string.Join(' ', fields));
        bool[][] targets = [cron._minutes, cron._hours, cron._days, cron._months, new bool[8]];
        for (int i = 0; i < 5; i++)
        {
            if (!ParseField(fields[i], Ranges[i].Min, Ranges[i].Max, targets[i], i == 4 ? 6 : Ranges[i].Max))
            {
                error = $"field {i + 1} (\"{fields[i]}\") must be *, a number from {Ranges[i].Min} to {Ranges[i].Max}, a range a-b, a list a,b or a step */n";
                return null;
            }
        }
        for (int d = 0; d < 8; d++)
        {
            if (targets[4][d])
            {
                cron._weekdays[d % 7] = true;
            }
        }
        cron._anyDay = fields[2] == "*";
        cron._anyWeekday = fields[4] == "*";
        error = null;
        return cron;
    }

    private static bool ParseField(string field, int min, int max, bool[] target, int stepEnd)
    {
        foreach (var part in field.Split(','))
        {
            int step = 1;
            string range = part;
            int slash = part.IndexOf('/');
            if (slash >= 0)
            {
                if (!int.TryParse(part[(slash + 1)..], out step) || step < 1)
                {
                    return false;
                }
                range = part[..slash];
                step = Math.Min(step, max - min + 1);
            }

            int from;
            int to;
            if (range == "*")
            {
                from = min;
                to = max;
            }
            else if (range.IndexOf('-') is var dash and > 0)
            {
                if (!int.TryParse(range[..dash], out from) || !int.TryParse(range[(dash + 1)..], out to))
                {
                    return false;
                }
            }
            else if (int.TryParse(range, out from))
            {
                to = slash >= 0 ? Math.Max(from, stepEnd) : from;
            }
            else
            {
                return false;
            }

            if (from < min || to > max || from > to)
            {
                return false;
            }
            for (int v = from; v <= to; v += step)
            {
                target[v] = true;
            }
        }
        return true;
    }

    public DateTime? NextAfter(DateTime after)
    {
        var t = new DateTime(after.Year, after.Month, after.Day, after.Hour, after.Minute, 0, after.Kind).AddMinutes(1);
        var limit = after.AddYears(5);
        while (t < limit)
        {
            if (!_months[t.Month])
            {
                t = new DateTime(t.Year, t.Month, 1, 0, 0, 0, t.Kind).AddMonths(1);
                continue;
            }
            if (!DayMatches(t))
            {
                t = t.Date.AddDays(1);
                continue;
            }
            if (!_hours[t.Hour])
            {
                t = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind).AddHours(1);
                continue;
            }
            if (!_minutes[t.Minute])
            {
                t = t.AddMinutes(1);
                continue;
            }
            return t;
        }
        return null;
    }

    private bool DayMatches(DateTime t)
    {
        bool day = _days[t.Day];
        bool weekday = _weekdays[(int)t.DayOfWeek];
        if (_anyDay && _anyWeekday)
        {
            return true;
        }
        if (_anyDay)
        {
            return weekday;
        }
        if (_anyWeekday)
        {
            return day;
        }
        return day || weekday;
    }
}
