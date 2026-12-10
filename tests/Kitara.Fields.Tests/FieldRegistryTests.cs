namespace Kitara.Fields.Tests;

public sealed class FieldRegistryTests
{
    [Fact]
    public void Registry_holds_exactly_the_codes_and_names_of_tag_fields_tsv()
    {
        var expected = ReferenceData.Rows("tag-fields.tsv")
            .Select(row => (Code: int.Parse(row[0], System.Globalization.CultureInfo.InvariantCulture), Name: row[1]))
            .OrderBy(field => field.Code)
            .ToList();

        var actual = FieldRegistry.All
            .Select(field => (Code: (int)field.Code, field.Name))
            .ToList();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Every_field_has_the_storage_class_and_data_type_of_the_LT06_catalog()
    {
        var expected = ReferenceData.Rows("field-catalog.tsv")
            .Select(row => $"{row[0]} {row[1]}: {row[2]} {row[3]}")
            .ToList();

        var actual = FieldRegistry.All
            .Select(field => $"{(int)field.Code} {field.Name}: {ClassName(field.StorageClass)} {field.DataType}")
            .ToList();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Data_types_have_the_numbers_of_field_data_types_tsv()
    {
        var expected = ReferenceData.Rows("field-data-types.tsv").Select(row => $"{row[0]} {row[1]}");

        var actual = Enum.GetValues<FieldDataType>().Select(type => $"{(int)type} {type}");

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(36)]
    [InlineData(37)]
    [InlineData(68)]
    [InlineData(69)]
    [InlineData(77)]
    [InlineData(90)]
    public void Gaps_in_the_code_range_have_no_field(int code) =>
        Assert.False(FieldRegistry.TryGet((FieldCode)code, out _));

    [Fact]
    public void Custom1_to_Custom20_are_File_fields() =>
        Assert.All(Named("Custom", 20), field => Assert.Equal(StorageClass.File, field.StorageClass));

    [Fact]
    public void Virtual1_to_Virtual50_are_Derived_fields() =>
        Assert.All(Named("Virtual", 50), field => Assert.Equal(StorageClass.Derived, field.StorageClass));

    [Fact]
    public void The_multi_value_fields_are_those_of_the_library_storage_model()
    {
        FieldCode[] expected =
        [
            FieldCode.AlbumArtist,
            FieldCode.Artist,
            FieldCode.Composer,
            FieldCode.Genre,
            FieldCode.Grouping,
            FieldCode.Lyricist,
            FieldCode.Mood,
            FieldCode.Occasion,
            FieldCode.Keywords,
        ];

        var actual = FieldRegistry.All.Where(field => field.IsMultiValue).Select(field => field.Code);

        Assert.Equal(expected.Order(), actual.Order());
    }

    [Theory]
    [InlineData("AlbumUniqueId", 7)]
    [InlineData("AlbumTrackCount", 7)]
    [InlineData("AlbumDuration", 7)]
    [InlineData("AlbumComplete", 7)]
    [InlineData("AlbumPlayed", 7)]
    [InlineData("AlbumDateAdded", 7)]
    [InlineData("AlbumLastPlayed", 7)]
    [InlineData("ArtistTrackCount", 7)]
    [InlineData("Rank", 7)]
    [InlineData("Random", 7)]
    [InlineData("HasPdf", 11)]
    [InlineData("ArtworkLocation", 12)]
    [InlineData("PictureDimensions", 12)]
    [InlineData("PictureCount", 12)]
    [InlineData("PictureLocation", 12)]
    [InlineData("PictureEncoding", 12)]
    [InlineData("Playlists", 14)]
    [InlineData("LibraryFilterName", 14)]
    [InlineData("GenreCategory", 23)]
    [InlineData("ArtistsWithPerformerRole", 10)]
    [InlineData("ArtistsWithGuestRole", 10)]
    [InlineData("ArtistsWithRemixerRole", 10)]
    [InlineData("InstrumentsPerformers", 24)]
    [InlineData("Highlight", 25)]
    public void A_derived_field_computed_later_records_its_owning_milestone(string name, int milestone)
    {
        var field = Assert.Single(FieldRegistry.All, field => field.Name == name);

        Assert.Equal(milestone, field.OwningMilestone);
        Assert.False(field.IsComputed);
    }

    [Fact]
    public void Virtual_fields_are_owned_by_milestone_23() =>
        Assert.All(Named("Virtual", 50), field => Assert.Equal(23, field.OwningMilestone));

    [Fact]
    public void Exactly_the_single_track_derived_fields_are_computed_now()
    {
        string[] expected =
        [
            "ArtistAndTitle", "TrackAndTitle", "DiscAndTrackNo", "AlbumAndYear", "DisplayTitle",
            "YearOnly", "Decade", "ArtistPeople", "ComposerPeople", "Artists", "ArtistsWithArtistRole",
            "Composers", "Genres", "GenreSplits", "HasLyrics", "FileReplayGain",
        ];

        var computed = FieldRegistry.All.Where(field => field.IsComputed).Select(field => field.Name);

        Assert.Equal(expected.Order(), computed.Order());
    }

    [Fact]
    public void Every_derived_field_not_computed_now_has_an_owning_milestone_and_no_other_field_does() =>
        Assert.All(FieldRegistry.All, field =>
            Assert.Equal(
                field.StorageClass == StorageClass.Derived && !field.IsComputed,
                field.OwningMilestone is not null));

    [Fact]
    public void Get_returns_the_field_for_its_code() =>
        Assert.Equal("Title", FieldRegistry.Get(FieldCode.Title).Name);

    [Fact]
    public void Get_refuses_a_code_no_field_has() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldRegistry.Get((FieldCode)77));

    private static IReadOnlyList<FieldDefinition> Named(string prefix, int count)
    {
        var names = Enumerable.Range(1, count).Select(n => prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
        var fields = FieldRegistry.All.Where(field => names.Contains(field.Name)).ToList();
        Assert.Equal(count, fields.Count);
        return fields;
    }

    // The catalog spells the database-only class as LT-06 does.
    private static string ClassName(StorageClass storageClass) =>
        storageClass == StorageClass.Db ? "DB" : storageClass.ToString();
}
