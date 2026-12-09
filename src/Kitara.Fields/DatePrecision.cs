namespace Kitara.Fields;

/// <summary>How much of a Date value is known: a Year tag may hold only "2001" or "2001-05".</summary>
public enum DatePrecision
{
    /// <summary>The year only.</summary>
    Year,

    /// <summary>The year and month.</summary>
    Month,

    /// <summary>The calendar day.</summary>
    Day,

    /// <summary>The day and the time of day.</summary>
    Full,
}
