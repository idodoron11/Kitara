using System.Globalization;

namespace Kitara.Fields.Tests;

public sealed class FieldValueTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(17, "17")]
    [InlineData(1234, "1234")]
    public void An_enum_value_holds_its_number_as_invariant_text_with_zero_not_empty(int number, string text)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
        try
        {
            var value = FieldValue.FromEnum(number);

            Assert.False(value.IsEmpty);
            Assert.Equal(text, value.Text);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
