using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Kitara.Audio;
using Kitara.Audio.Tests;

namespace Kitara.Playback.Tests;

/// <summary>The user's own <b>Equaliser presets</b>, in real files in a temporary folder.</summary>
public sealed partial class EqualiserPresetStoreTests : IDisposable
{
    private static readonly EqualiserCurve Ten = new(-2.5, 1, 2, 3.1, -4.2, 0, 0.1, -0.1, 15, -15, 7.7);
    private static readonly EqualiserCurve Fifteen = new(3, 6, -3, 4, 0, -5, 2, 7, -1, 3, -6, 5, 1, -4, 8, -2.9);

    private readonly string _root = TestMedia.TempFolder();
    private readonly ListLogger<EqualiserPresetStore> _log = new();
    private EqualiserPresetStore _store;

    public EqualiserPresetStoreTests() => _store = Open();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder => Path.Combine(_root, "Equaliser");

    private EqualiserPresetStore Open(Action<string, string>? move = null)
    {
        var store = move is null ? new EqualiserPresetStore(Folder, _log) : new EqualiserPresetStore(Folder, _log) { MoveIntoPlace = move };
        store.Reload();
        return store;
    }

    private string[] Files => Directory.Exists(Folder) ? [.. Directory.GetFileSystemEntries(Folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)] : [];

    private string Put(string file, string text, Encoding? encoding = null)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, file);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    /// <summary>A file with these gains and nothing else to read.</summary>
    private static string Text(params string[] gains) => "[Equalizer]\r\n" + string.Concat(gains.Select((gain, i) => $"Left{i + 1}={gain}\r\n"));

    private static string TextOf(int bands) => Text([.. Enumerable.Repeat("1", bands)]);

    // ------------------------------------------------------------------ saving

    [Fact]
    public void Without_a_folder_there_are_only_the_built_in_presets_and_none_is_made()
    {
        Assert.Equal(EqualiserPresets.BuiltIn.Select(p => p.Name), _store.All.Select(p => p.Name));
        Assert.False(Directory.Exists(Folder));
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public void A_saved_preset_reloads_with_the_same_bands_and_values()
    {
        Assert.Equal((true, "Mine"), _store.Save("Mine", Ten));
        Assert.Equal((true, "Mine too"), _store.Save(" Mine too ", Fifteen));

        foreach (var store in new[] { _store, Open() })
        {
            Assert.Equal(Ten, store.Find("Mine")!.Curve);
            Assert.Equal(Fifteen, store.Find("Mine too")!.Curve);
            Assert.True(store.IsOwn("Mine"));
        }

        Assert.Equal(["Mine too.sde", "Mine.sde"], Files); // and nothing left from writing them
    }

    [Fact]
    public void Gains_finer_than_a_tenth_come_back_too()
    {
        var fine = new EqualiserCurve(0.05, 1.25, 2.125, 0, 0, 0, 0, 0, 0, 0, -3.333);
        _store.Save("Fine", fine);
        Assert.Equal(fine, Open().Find("Fine")!.Curve);
    }

    [Fact]
    public void It_is_written_as_other_programs_read_it_in_any_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            _store.Save("Mine", Ten);
            Assert.Equal(Ten, Open().Find("Mine")!.Curve);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Equal(
            "[Equalizer]\r\nLeftPreamp=-2.5\r\nRightPreamp=-2.5\r\nLeft1=1.0\r\nRight1=1.0\r\nLeft2=2.0\r\nRight2=2.0\r\nLeft3=3.1\r\nRight3=3.1\r\n"
            + "Left4=-4.2\r\nRight4=-4.2\r\nLeft5=0.0\r\nRight5=0.0\r\nLeft6=0.1\r\nRight6=0.1\r\nLeft7=-0.1\r\nRight7=-0.1\r\nLeft8=15.0\r\nRight8=15.0\r\n"
            + "Left9=-15.0\r\nRight9=-15.0\r\nLeft10=7.7\r\nRight10=7.7\r\nBands=10\r\n",
            Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(Folder, "Mine.sde"))));
    }

    [Theory]
    [InlineData("Mine")]
    [InlineData("MINE")] // the same file on Windows and macOS, so treated as such everywhere
    public void A_preset_of_the_users_is_replaced_only_when_asked_to(string name)
    {
        _store.Save("Mine", Ten);

        Assert.Equal((false, "Mine"), _store.Save(name, Fifteen));
        Assert.Equal(Ten, Open().Find("Mine")!.Curve);

        Assert.Equal((true, "Mine"), _store.Save(name, Fifteen, replace: true));
        Assert.Equal(Fifteen, Open().Find("Mine")!.Curve);
        Assert.Equal(["Mine.sde"], Files);
    }

    [Fact]
    public void A_file_that_holds_no_preset_is_not_replaced_unasked_either()
    {
        var path = Put("Mine.sde", "something else");

        Assert.Equal((false, "Mine"), _store.Save("Mine", Ten));

        Assert.Equal("something else", File.ReadAllText(path));
    }

    [Fact]
    public void A_file_copied_in_since_the_last_look_is_not_replaced_unasked()
    {
        Put("Mine.sde", TextOf(15));
        Assert.Null(_store.Find("Mine"));

        Assert.Equal((false, "Mine"), _store.Save("Mine", Ten));
    }

    [Fact]
    public void When_a_preset_cannot_be_replaced_the_old_one_is_still_there()
    {
        _store.Save("Mine", Ten);
        // A folder in the file's place can't be written over on any system.
        Directory.CreateDirectory(Path.Combine(Folder, "Other.sde"));

        Assert.ThrowsAny<SystemException>(() => _store.Save("Other", Fifteen, replace: true));

        Assert.Equal(["Mine.sde", "Other.sde"], Files); // no temporary file left either
        Assert.Equal(Ten, Open().Find("Mine")!.Curve);
        Assert.Null(_store.Find("Other"));
    }

    [Fact]
    public void Replacing_a_preset_never_writes_into_the_old_file()
    {
        // A crash in the middle would leave the old file as this second name for it shows it: whole.
        var path = Put("Mine.sde", TextOf(15));
        var second = Path.Combine(_root, "second name");
        Assert.True(OperatingSystem.IsWindows() ? CreateHardLink(second, path, 0) : Link(path, second) == 0);

        Assert.True(_store.Save("Mine", Ten, replace: true).IsSaved);

        Assert.Equal(TextOf(15), File.ReadAllText(second));
        Assert.Equal(Ten, Open().Find("Mine")!.Curve);
    }

    [LibraryImport("kernel32", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string newName, string path, nint security);

    [LibraryImport("libc", EntryPoint = "link", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Link(string path, string newName);

    [Fact]
    public async Task A_file_that_comes_while_a_preset_is_being_written_is_not_replaced_unasked()
    {
        // Two stores on one folder, as two programs: only one of them can be the first with a name.
        var other = Open();
        for (var i = 0; i < 25; i++)
        {
            var name = $"Mine {i}";
            using var start = new Barrier(2);
            bool Saves(EqualiserPresetStore store, EqualiserCurve curve)
            {
                start.SignalAndWait();
                try
                {
                    return store.Save(name, curve).IsSaved;
                }
                catch (IOException)
                {
                    return false; // the other file came after the look at the folder
                }
            }

            var saved = await Task.WhenAll(Task.Run(() => Saves(_store, Ten)), Task.Run(() => Saves(other, Fifteen)));

            Assert.True(saved[0] != saved[1], $"round {i}: {(saved[0] ? "both" : "neither")} saved it");
            Assert.Equal(saved[0] ? Ten : Fifteen, Open().Find(name)!.Curve);
        }

        Assert.Equal(25, Files.Length);
    }

    [Fact]
    public void A_name_is_taken_before_the_preset_is_moved_into_place()
    {
        // The other program comes at the last moment.
        (bool IsSaved, string Name)? others = null;
        var store = Open((from, to) =>
        {
            others = _store.Save("Mine", Fifteen);
            File.Move(from, to, overwrite: true);
        });

        Assert.True(store.Save("Mine", Ten).IsSaved);

        Assert.Equal((false, "Mine"), others);
        Assert.Equal(Ten, Open().Find("Mine")!.Curve);
        Assert.Equal(["Mine.sde"], Files);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("what another program wrote there meanwhile")]
    public void When_a_new_preset_cannot_be_moved_into_place_only_what_was_made_for_it_goes(string? others)
    {
        _store.Save("Other", Fifteen);
        var store = Open((_, to) =>
        {
            if (others is not null) File.WriteAllText(to, others);
            throw new IOException("no");
        });

        Assert.Throws<IOException>(() => store.Save("Mine", Ten));

        Assert.Equal(others is null ? ["Other.sde"] : ["Mine.sde", "Other.sde"], Files);
        if (others is not null) Assert.Equal(others, File.ReadAllText(Path.Combine(Folder, "Mine.sde")));
        Assert.Null(store.Find("Mine"));
    }

    [Fact]
    public void When_a_preset_cannot_be_moved_over_the_old_one_that_stays()
    {
        _store.Save("Mine", Ten);
        var empty = Put("Empty.sde", "");
        var store = Open((_, _) => throw new IOException("no"));

        Assert.Throws<IOException>(() => store.Save("Mine", Fifteen, replace: true));
        Assert.Throws<IOException>(() => store.Save("Empty", Fifteen, replace: true));

        Assert.Equal(["Empty.sde", "Mine.sde"], Files);
        Assert.Equal(Ten, Open().Find("Mine")!.Curve);
        Assert.Equal(0, new FileInfo(empty).Length);
    }

    [Fact]
    public void An_empty_file_left_by_a_crash_is_no_preset_and_can_be_replaced()
    {
        Put("Mine.sde", "");
        _store.Reload();
        Assert.Null(_store.Find("Mine"));

        Assert.Equal((false, "Mine"), _store.Save("Mine", Ten)); // another program may be about to fill it
        Assert.Equal((true, "Mine"), _store.Save("Mine", Ten, replace: true));

        Assert.Equal(Ten, _store.Find("Mine")!.Curve);
        Assert.Equal(["Mine.sde"], Files);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_saved_preset_counts_at_once_though_its_file_cannot_be_read_for_a_moment(bool replace)
    {
        if (replace) _store.Save("Mine", Fifteen);
        FileStream? held = null;
        var changes = 0;
        var store = Open((from, to) =>
        {
            File.Move(from, to, overwrite: true);
            held = new FileStream(to, FileMode.Open, FileAccess.ReadWrite, FileShare.None); // as a virus scanner may
        });
        store.Changed += (_, _) => changes++;

        try
        {
            Assert.True(store.Save("Mine", Ten, replace).IsSaved);
            Assert.Equal((Ten, true, 1), (store.Find("Mine")?.Curve, store.IsOwn("Mine"), changes));
        }
        finally
        {
            held?.Dispose();
        }

        store.Reload();
        Assert.Equal((Ten, 1), (store.Find("Mine")!.Curve, changes));
    }

    [Fact]
    public void Saving_and_deleting_count_at_once_though_the_folder_cannot_be_read_for_a_moment()
    {
        _store.Save("Mine", Fifteen);
        _store.Save("Other", Fifteen);
        var store = Open((from, to) =>
        {
            File.Move(from, to, overwrite: true);
            AllowListing(false);
        });

        try
        {
            store.Save("Mine", Ten, replace: true);
            Assert.ThrowsAny<UnauthorizedAccessException>(() => Files);
            Assert.Equal((Ten, Fifteen), (store.Find("Mine")!.Curve, store.Find("Other")!.Curve));

            store.Delete("Mine");
            Assert.Equal((null, Fifteen), (store.Find("Mine"), store.Find("Other")!.Curve));
        }
        finally
        {
            AllowListing(true);
        }

        Assert.Equal(["Other.sde"], Files);
    }

    /// <summary>Whether the user may see which files the folder has. Writing and deleting in it go on.</summary>
    private void AllowListing(bool isAllowed)
    {
        if (OperatingSystem.IsWindows())
        {
            var folder = new DirectoryInfo(Folder);
            var security = folder.GetAccessControl();
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            if (isAllowed) security.RemoveAccessRule(rule);
            else security.AddAccessRule(rule);
            folder.SetAccessControl(security);
        }
        else
        {
            const UnixFileMode change = UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.SetUnixFileMode(Folder, isAllowed ? change | UnixFileMode.UserRead : change);
        }
    }

    [Fact]
    public void Where_no_folder_can_be_made_saving_fails_and_the_built_in_presets_stay()
    {
        File.WriteAllText(Folder, "a file with the folder's name");

        Assert.ThrowsAny<IOException>(() => _store.Save("Mine", Ten));

        _store.Reload();
        Assert.Equal(EqualiserPresets.BuiltIn.Count, _store.All.Count);
    }

    // ------------------------------------------------------------------ names

    [Theory]
    [InlineData("", PresetNameProblem.Empty)]
    [InlineData(" \t ", PresetNameProblem.Empty)]
    [InlineData("a/b", PresetNameProblem.Character)]
    [InlineData("..\\b", PresetNameProblem.Character)]
    [InlineData("a:b", PresetNameProblem.Character)]
    [InlineData("What?", PresetNameProblem.Character)]
    [InlineData("..", PresetNameProblem.Dot)]
    [InlineData(".hidden", PresetNameProblem.Dot)]
    [InlineData("Loud.", PresetNameProblem.Dot)]
    [InlineData("con", PresetNameProblem.Reserved)]
    [InlineData("NUL.loud", PresetNameProblem.Reserved)]
    [InlineData("Lpt1", PresetNameProblem.Reserved)]
    [InlineData("manual", PresetNameProblem.Reserved)]
    [InlineData("Auto-Select by Genre", PresetNameProblem.Reserved)]
    public void A_name_that_no_file_can_have_on_every_system_is_refused(string name, PresetNameProblem problem)
    {
        Assert.Equal(problem, EqualiserPresetName.Check(EqualiserPresetName.Tidy(name)));
        Assert.Throws<ArgumentException>(() => _store.Save(name, Ten));
        Assert.Empty(Files);
    }

    [Fact]
    public void A_name_too_long_or_with_half_a_character_is_refused()
    {
        Assert.Equal(PresetNameProblem.None, EqualiserPresetName.Check(new string('a', 120)));
        Assert.Equal(PresetNameProblem.TooLong, EqualiserPresetName.Check(new string('a', 121)));
        Assert.Equal(PresetNameProblem.TooLong, EqualiserPresetName.Check(new string('ש', 61))); // two bytes each
        Assert.Equal(PresetNameProblem.Character, EqualiserPresetName.Check(EqualiserPresetName.Tidy("a\ud83c")));
    }

    [Theory]
    [InlineData("Rock & Roll (live) №1!")]
    [InlineData("Loud 1.5")]
    [InlineData("רוק")]
    [InlineData("🎸")]
    [InlineData("Console")]
    [InlineData("Com10")]
    public void Any_other_name_works(string name)
    {
        Assert.Equal((true, name), _store.Save(name, Ten));
        Assert.Equal(Ten, Open().Find(name)!.Curve);
    }

    [Fact]
    public void A_letter_that_Unicode_writes_in_two_ways_makes_one_name()
    {
        // As a file copied from an older Mac has it: e and a combining accent.
        Put("Cafe\u0301.sde", TextOf(10));
        _store.Reload();
        Assert.True(_store.IsOwn("Caf\u00e9"));

        Assert.False(_store.Save("Cafe\u0301", Ten).IsSaved);
        Assert.Equal((true, "Caf\u00e9"), _store.Save("Caf\u00e9", Ten, replace: true));
        Assert.Single(Files);
        Assert.Equal(Ten, _store.Find("Caf\u00e9")!.Curve);
        _store.Delete("Caf\u00e9");
        Assert.Empty(Files);
    }

    [Fact]
    public void A_control_character_becomes_a_space()
    {
        Assert.Equal((true, "Late night rock"), _store.Save("Late\tnight\nrock\r", Ten));
        Assert.Equal(["Late night rock.sde"], Files);
    }

    // ------------------------------------------------------------------ beside the built-in ones, and deleting

    [Fact]
    public void An_own_preset_takes_the_place_of_a_built_in_one_until_it_is_deleted()
    {
        var builtIn = _store.Find("Rock")!.Curve;
        Assert.False(_store.IsOwn("Rock"));

        Assert.True(_store.Save("Rock", Fifteen).IsSaved); // no question: nothing of the user's is replaced

        Assert.Equal(Fifteen, _store.Find("Rock")!.Curve);
        Assert.Equal(EqualiserPresets.BuiltIn.Select(p => p.Name), _store.All.Select(p => p.Name));
        _store.Delete("Rock");
        Assert.Equal(builtIn, _store.Find("Rock")!.Curve);
        Assert.False(_store.IsOwn("Rock"));
    }

    [Fact]
    public void Own_presets_stand_among_the_others_by_name()
    {
        _store.Save("Bebop", Ten);
        _store.Save("zydeco", Ten);

        var names = _store.All.Select(p => p.Name).ToList();
        Assert.Equal(["Bass Reducer", "Bebop", "Classical"], names[2..5]);
        Assert.Equal("zydeco", names[^1]);
    }

    [Fact]
    public void Deleting_removes_one_file_only_and_never_a_built_in_preset()
    {
        _store.Save("Mine", Ten);
        _store.Save("Mine too", Ten);
        Put("Mine.sde.bak", "a copy");
        Put("Damaged.sde", "something else");

        _store.Delete("Mine");
        _store.Delete("Rock");
        _store.Delete("mine too");
        _store.Delete("Damaged");
        _store.Delete(Path.Combine("..", "Equaliser", "Mine too"));

        Assert.Equal(["Damaged.sde", "Mine too.sde", "Mine.sde.bak"], Files);
        Assert.Equal((null, true), (_store.Find("Mine"), _store.Find("Rock") is not null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Of_two_files_with_one_name_the_one_that_was_read_is_deleted_or_replaced(bool replace)
    {
        var damaged = Put("Cafe\u0301.sde", "something else"); // é in two characters, and first by name
        var good = Put("Caf\u00e9.sde", TextOf(10));
        Assert.SkipWhen(Files.Length == 1, "the file system takes the two names for one"); // macOS
        _store.Reload();
        Assert.True(_store.IsOwn("Caf\u00e9"));

        if (replace) _store.Save("Caf\u00e9", Ten, replace: true);
        else _store.Delete("Caf\u00e9");

        Assert.Equal("something else", File.ReadAllText(damaged));
        Assert.Equal(replace, File.Exists(good));
        Assert.Equal(replace ? Ten : null, _store.Find("Caf\u00e9")?.Curve);
    }

    [Fact]
    public void Names_that_compare_as_equal_have_one_order()
    {
        const string shy = "RO\u00adCK"; // an invisible hyphen, which sorting passes over
        _store.Save(shy, Ten);
        var before = _store.All.Select(p => p.Name).ToList();

        _store.Save("Rock", Ten); // now it is a file as well

        Assert.Equal(before, _store.All.Select(p => p.Name));
        Assert.Equal([shy, "Rock"], before.Where(name => name is shy or "Rock"));
    }

    [Fact]
    public void Deleting_a_preset_whose_file_or_folder_is_gone_is_fine()
    {
        _store.Save("Mine", Ten);
        Directory.Delete(Folder, recursive: true);

        _store.Delete("Mine");

        Assert.Null(_store.Find("Mine"));
    }

    // ------------------------------------------------------------------ files from elsewhere

    [Fact]
    public void A_file_copied_in_appears_with_the_next_look_and_is_left_as_it_is()
    {
        // As shipped with another program: a misspelt key, the last band after Bands=, and whole numbers.
        const string text = "[Equalizer]\r\nLeftPreamp=0\r\nRightreamp=0\r\nLeft1=5.9\r\nRight1=5.9\r\nLeft2=4.8\r\nRight2=4.8\r\nLeft3=1.5\r\nRight3=1.5\r\n"
            + "Left4=-1.8\r\nRight4=-1.8\r\nLeft5=-4.6\r\nRight5=-4.6\r\nLeft6=-1.1\r\nRight6=-1.1\r\nLeft7=2.6\r\nRight7=2.6\r\nLeft8=5.5\r\nRight8=5.5\r\n"
            + "Left9=6.6\r\nRight9=6.6\r\nBands=10\r\nLeft10=7\r\nRight10=7\r\n";
        var path = Put("Copied.SDE", text);
        var changes = 0;
        _store.Changed += (_, _) => changes++;

        _store.Reload();
        var all = _store.All;
        _store.Reload();

        Assert.Equal(new EqualiserCurve(0, 5.9, 4.8, 1.5, -1.8, -4.6, -1.1, 2.6, 5.5, 6.6, 7), _store.Find("Copied")!.Curve);
        Assert.Same(all, _store.All);
        Assert.Equal(1, changes);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("1,5", 1.5)]
    [InlineData("1.5", 1.5)]
    [InlineData(" - 1.5\t", -1.5)]
    [InlineData("\u22121,5", -1.5)]
    [InlineData("+3", 3)]
    [InlineData("20", 15)]
    [InlineData("-1000", -15)]
    [InlineData("loud", 0)]
    [InlineData("", 0)]
    [InlineData("NaN", 0)]
    [InlineData("Infinity", 0)]
    [InlineData("-∞", 0)]
    [InlineData("1=2", 0)]
    public void A_gain_is_read_however_it_was_written(string written, double gain)
    {
        Put("Mine.sde", $"[EQUALIZER]\nleftpreamp={written}\nBands=15\nleft1 = {written}\nLeft10=2");

        _store.Reload();

        // Bands= is wrong here, and the lines between are missing.
        Assert.Equal(new EqualiserCurve(gain, gain, 0, 0, 0, 0, 0, 0, 0, 0, 2), _store.Find("Mine")!.Curve);
    }

    [Fact]
    public void Byte_order_marks_are_understood()
    {
        Put("8.sde", TextOf(10), new UTF8Encoding(true));
        Put("16.sde", TextOf(15), Encoding.Unicode);

        _store.Reload();

        Assert.Equal((10, 15), (_store.Find("8")!.Curve.Gains.Count, _store.Find("16")!.Curve.Gains.Count));
    }

    [Fact]
    public void Damaged_files_do_not_stop_the_others_and_are_logged_once()
    {
        Put("Empty.sde", "");
        Put("No header.sde", TextOf(10)[13..]);
        Put("Cut off.sde", TextOf(4));
        Put("Many.sde", TextOf(31));
        Put("Binary.sde", new string('\0', 5000));
        Put("Huge.sde", TextOf(10) + new string('x', 70_000));
        Put("Manual.sde", TextOf(10));
        Put("._Good.sde", "macOS keeps attributes here");
        Put("Good.sde", TextOf(10));
        using (new FileStream(Put("Locked.sde", TextOf(10)), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            _store.Reload();
            Assert.Equal((true, false), (_store.IsOwn("Good"), _store.IsOwn("Locked")));
            Assert.Equal(EqualiserPresets.BuiltIn.Count + 1, _store.All.Count);
            Assert.Equal(8, _log.Entries.Count);
            _store.Reload();
            Assert.Equal(8, _log.Entries.Count);
        }

        _store.Reload();
        Assert.True(_store.IsOwn("Locked"));
    }

    [Fact]
    public void A_preset_whose_file_another_program_holds_for_a_moment_stays()
    {
        _store.Save("Mine", Ten);
        var changes = 0;
        _store.Changed += (_, _) => changes++;

        using (new FileStream(Path.Combine(Folder, "Mine.sde"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) _store.Reload();

        Assert.Equal((Ten, 0), (_store.Find("Mine")!.Curve, changes));
        Assert.Single(_log.Entries);
        Put("Mine.sde", "something else"); // and one that can be read counts as it is
        _store.Reload();
        Assert.Null(_store.Find("Mine"));
    }
}
