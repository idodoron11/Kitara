namespace Kitara.Fields.Tests;

public sealed class FieldValuesTests
{
    [Fact]
    public void A_field_given_no_values_is_not_set()
    {
        FieldCode[] codes = [FieldCode.Title, FieldCode.Artist, FieldCode.Genre];

        var values = FieldValues.FromLists(codes, [[FieldValue.FromString("Song")], [], [FieldValue.FromString("Rock"), FieldValue.FromString("Pop")]]);

        Assert.Equal(2, values.Count);
        Assert.Equal([FieldCode.Title, FieldCode.Genre], values.Codes);
        Assert.Equal("Song", values[FieldCode.Title].Text);
        Assert.True(values[FieldCode.Artist].IsEmpty);
        Assert.True(values[FieldCode.Album].IsEmpty);
        Assert.Empty(values.GetList(FieldCode.Artist));
        Assert.Equal(["Rock", "Pop"], values.GetList(FieldCode.Genre).Select(value => value.Text));
    }

    [Fact]
    public void Every_field_needs_its_list() =>
        Assert.Throws<ArgumentException>(() => FieldValues.FromLists([FieldCode.Title], []));
}
