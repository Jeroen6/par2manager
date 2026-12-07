namespace Par2Manager.Core;

/// <summary>Formats dates as "today", "3 weeks ago", "2 years ago".</summary>
public static class RelativeTime
{
    public static string Format(DateTime? utc, DateTime nowUtc, string none = "never")
    {
        if (utc is not { } t) return none;
        var localNow = nowUtc.ToLocalTime().Date;
        var localThen = t.ToLocalTime().Date;
        int days = (int)(localNow - localThen).TotalDays;
        if (days < 0) return "in the future";
        if (days == 0) return "today";
        if (days == 1) return "yesterday";
        if (days < 14) return $"{days} days ago";
        if (days < 60) return $"{days / 7} weeks ago";
        int months = (localNow.Year - localThen.Year) * 12 + localNow.Month - localThen.Month;
        if (localNow.Day < localThen.Day) months--;
        if (months < 24) return months <= 1 ? "1 month ago" : $"{months} months ago";
        return $"{months / 12} years ago";
    }
}
