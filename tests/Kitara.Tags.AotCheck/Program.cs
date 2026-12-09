// Opens an MP3 and a FLAC through TagLib.File.Create, the path that relies on TagLib#'s
// file-type registration, and checks the file class, audio properties and tags it read.
// Expected values are those asserted by TagLib#'s own tests for these samples
// (Id3V2FormatTest, FlacFormatTest). Exit code 0 means every check passed.

if (args.Length != 1)
{
    Console.Error.WriteLine("usage: Kitara.Tags.AotCheck <TagLib# samples folder>");
    return 2;
}

var failures = new List<string>();

Check(Path.Combine(args[0], "sample_v2_only.mp3"), typeof(TagLib.Mpeg.AudioFile), "MP3 title", "MP3 artist");
Check(Path.Combine(args[0], "sample.flac"), typeof(TagLib.Flac.File), "FLAC title", "FLAC artist");

foreach (var failure in failures)
{
    Console.Error.WriteLine("FAIL " + failure);
}

Console.WriteLine(failures.Count == 0 ? "TagLib# AOT check passed" : $"TagLib# AOT check failed ({failures.Count})");
return failures.Count == 0 ? 0 : 1;

void Check(string path, Type expectedClass, string title, string artist)
{
    var name = Path.GetFileName(path);
    try
    {
        using var file = TagLib.File.Create(path);
        Expect(file.GetType() == expectedClass, $"{name}: class {file.GetType()}, expected {expectedClass}");
        Expect(file.Properties.AudioSampleRate == 44100, $"{name}: sample rate {file.Properties.AudioSampleRate}");
        Expect(file.Tag.Title == title, $"{name}: title '{file.Tag.Title}', expected '{title}'");
        Expect(file.Tag.FirstPerformer == artist, $"{name}: artist '{file.Tag.FirstPerformer}', expected '{artist}'");
        Console.WriteLine($"ok   {name}: {file.GetType().Name}, '{file.Tag.FirstPerformer} - {file.Tag.Title}'");
    }
    catch (Exception e)
    {
        failures.Add($"{name}: {e.GetType().Name}: {e.Message}");
    }

    void Expect(bool condition, string message)
    {
        if (!condition)
        {
            failures.Add(message);
        }
    }
}
