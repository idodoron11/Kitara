// Opens an MP3 and a FLAC through TagLib.File.Create, the path that relies on TagLib#'s
// file-type registration, and checks the file class, audio properties and tags it read.
// Expected values are those asserted by TagLib#'s own tests for these samples
// (Id3V2FormatTest, FlacFormatTest, and the fork's SpeexFormatTest, OggFlacFormatTest,
// DsdiffFormatTest, DsdFormatTest for the registered additional formats). Exit code 0 means
// every check passed.

if (args.Length != 1)
{
    Console.Error.WriteLine("usage: Kitara.Tags.AotCheck <TagLib# samples folder>");
    return 2;
}

var failures = new List<string>();

Check(Path.Combine(args[0], "sample_v2_only.mp3"), typeof(TagLib.Mpeg.AudioFile), "MP3 title", "MP3 artist");
Check(Path.Combine(args[0], "sample.flac"), typeof(TagLib.Flac.File), "FLAC title", "FLAC artist");

// The fork's additional formats: a codec provider, a mime type and two resolvers.
TagLib.AdditionalFormats.Register();
Check(Path.Combine(args[0], "sample.spx"), typeof(TagLib.Ogg.File), "Speex title", "Speex artist", 32000);
Check(Path.Combine(args[0], "sample_flac.oga"), typeof(TagLib.Ogg.File), "Ogg FLAC title", "Ogg FLAC artist");
Check(Path.Combine(args[0], "sample.dff"), typeof(TagLib.Dsdiff.File), "Dsdiff title", "Dsdiff artist", 2822400);
Check(Path.Combine(args[0], "sample_dff.dsd"), typeof(TagLib.Dsdiff.File), "Dsdiff title", "Dsdiff artist", 2822400);
Check(Path.Combine(args[0], "sample_dsf.dsd"), typeof(TagLib.Dsf.File), "Dsf title", "Dsf artist", 2822400);

foreach (var failure in failures)
{
    Console.Error.WriteLine("FAIL " + failure);
}

Console.WriteLine(failures.Count == 0 ? "TagLib# AOT check passed" : $"TagLib# AOT check failed ({failures.Count})");
return failures.Count == 0 ? 0 : 1;

void Check(string path, Type expectedClass, string title, string artist, int sampleRate = 44100)
{
    var name = Path.GetFileName(path);
    try
    {
        using var file = TagLib.File.Create(path);
        Expect(file.GetType() == expectedClass, $"{name}: class {file.GetType()}, expected {expectedClass}");
        Expect(file.Properties.AudioSampleRate == sampleRate, $"{name}: sample rate {file.Properties.AudioSampleRate}");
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
