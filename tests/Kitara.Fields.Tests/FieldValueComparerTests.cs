using System.Globalization;

namespace Kitara.Fields.Tests;

public sealed class FieldValueComparerTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    [Fact]
    public void Strings_sort_alphabetically_ignoring_case_with_empty_first()
    {
        FieldValue[] values =
        [
            FieldValue.FromString("beatles"),
            FieldValue.FromString("ABBA"),
            FieldValue.Empty,
            FieldValue.FromString("Abba Gold"),
            FieldValue.FromString("Coldplay"),
        ];

        var sorted = values.Order(FieldValueComparer.For(FieldDataType.String, English)).Select(v => v.Text);

        Assert.Equal([null, "ABBA", "Abba Gold", "beatles", "Coldplay"], sorted);
    }

    [Fact]
    public void Numbers_sort_numerically_so_2_comes_before_10_with_empty_first()
    {
        FieldValue[] values =
        [
            FieldValue.FromNumber(10),
            FieldValue.Empty,
            FieldValue.FromNumber(2),
            FieldValue.FromNumber(-6.5),
            FieldValue.FromNumber(2.5),
        ];

        var sorted = values.Order(FieldValueComparer.For(FieldDataType.Number, English)).Select(v => v.Number);

        Assert.Equal([null, -6.5, 2, 2.5, 10], sorted);
    }

    [Fact]
    public void Dates_sort_chronologically_with_a_partial_date_before_the_fuller_dates_inside_it()
    {
        FieldValue[] values =
        [
            FieldValue.FromDate(new DateTime(2001, 5, 12, 14, 30, 0), DatePrecision.Full),
            FieldValue.FromDate(new DateTime(2001, 5, 12), DatePrecision.Day),
            FieldValue.FromDate(new DateTime(2001, 1, 1), DatePrecision.Year),
            FieldValue.Empty,
            FieldValue.FromDate(new DateTime(2001, 5, 1), DatePrecision.Month),
            FieldValue.FromDate(new DateTime(1999, 12, 31), DatePrecision.Day),
        ];

        var sorted = values.Order(FieldValueComparer.For(FieldDataType.Date, English))
            .Select(v => v.Date is { } date ? $"{date:yyyy-MM-dd HH:mm} {v.DatePrecision}" : "empty");

        Assert.Equal(
            [
                "empty",
                "1999-12-31 00:00 Day",
                "2001-01-01 00:00 Year",
                "2001-05-01 00:00 Month",
                "2001-05-12 00:00 Day",
                "2001-05-12 14:30 Full",
            ],
            sorted);
    }

    [Fact]
    public void A_partial_date_keeps_only_the_parts_its_precision_names() =>
        Assert.Equal(
            new DateTime(2001, 1, 1),
            FieldValue.FromDate(new DateTime(2001, 5, 12, 14, 30, 0), DatePrecision.Year).Date);

    [Fact]
    public void Times_sort_by_duration_with_empty_first()
    {
        FieldValue[] values =
        [
            FieldValue.FromTime(TimeSpan.FromMinutes(10)),
            FieldValue.FromTime(TimeSpan.FromSeconds(59)),
            FieldValue.Empty,
            FieldValue.FromTime(TimeSpan.FromSeconds(185)),
        ];

        var sorted = values.Order(FieldValueComparer.For(FieldDataType.Time, English)).Select(v => v.Time);

        Assert.Equal([null, TimeSpan.FromSeconds(59), TimeSpan.FromSeconds(185), TimeSpan.FromMinutes(10)], sorted);
    }

    [Fact]
    public void Ratings_sort_by_stars_with_no_rating_before_zero_stars()
    {
        // LT-06: ratings are held as 0-100 in steps of 10 (half stars); -1 means no rating.
        FieldValue[] values =
        [
            FieldValue.FromRating(100),
            FieldValue.FromRating(0),
            FieldValue.FromRating(-1),
            FieldValue.FromRating(50),
            FieldValue.FromRating(10),
        ];

        var sorted = values.Order(FieldValueComparer.For(FieldDataType.Rating, English)).Select(v => v.Rating);

        Assert.Equal([null, 0, 10, 50, 100], sorted);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(101)]
    [InlineData(55)]
    public void A_rating_outside_0_to_100_in_steps_of_10_is_refused(int rating) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldValue.FromRating(rating));

    [Fact]
    public void Booleans_sort_false_before_true_with_empty_first()
    {
        FieldValue[] values = [FieldValue.FromBoolean(true), FieldValue.Empty, FieldValue.FromBoolean(false)];

        var sorted = values.Order(FieldValueComparer.For(FieldDataType.Boolean, English)).Select(v => v.Boolean);

        Assert.Equal([null, false, true], sorted);
    }

    [Theory]
    [InlineData(FieldDataType.String)]
    [InlineData(FieldDataType.Date)]
    [InlineData(FieldDataType.Boolean)]
    public void A_value_of_another_data_type_is_refused(FieldDataType dataType) =>
        Assert.Throws<ArgumentException>(() =>
            FieldValueComparer.For(dataType, English).Compare(FieldValue.FromNumber(1), FieldValue.FromTime(TimeSpan.Zero)));

    [Fact]
    public void Empty_values_are_equal_to_each_other() =>
        Assert.Equal(0, FieldValueComparer.For(FieldDataType.Number, English).Compare(FieldValue.Empty, FieldValue.Empty));

    [Theory]
    [InlineData(FieldDataType.Enum)]
    [InlineData(FieldDataType.Url)]
    public void Enum_and_Url_values_compare_as_text(FieldDataType dataType) =>
        Assert.True(FieldValueComparer.For(dataType, English).Compare(FieldValue.FromString("b"), FieldValue.FromString("A")) > 0);
}
