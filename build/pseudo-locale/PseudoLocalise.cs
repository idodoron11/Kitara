// The MSBuild task behind PseudoLocale.targets: writes the pseudo-locale's .resx files from the
// English ones. Compiled at build by RoslynCodeTaskFactory against .NET Standard, so it keeps to
// what .NET Standard 2.0 offers.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

/// <summary>
/// Turns each English string into its pseudo-locale form: "[" + the text with every letter
/// accented + filler + "]". The filler makes the text at least 40 % longer, as many translations
/// are; the brackets show at a glance whether the text was cut. ICU arguments ({count},
/// {count, plural, one {...} other {...}}) keep their names, types and keywords, and the text of
/// each plural or select case is accented in turn.
/// </summary>
public sealed class PseudoLocalise : Task
{
    private const string Accented =
        "ÁƁÇĎÉƑĜĤÎĴĶĻḾÑÖÞǪŔŠŢÛṼŴẌÝŽ" +
        "áƀçďéƒĝĥîĵķļḿñöþǫŕšţûṽŵẍýž";

    private const string Filler = "ļöŕéḿ îþšûḿ ðöļöŕ šîţ áḿéţ ";

    /// <summary>The English .resx files.</summary>
    [Required]
    public ITaskItem[] Sources { get; set; } = new ITaskItem[0];

    /// <summary>The culture name the files are written for ("en-XA").</summary>
    [Required]
    public string Culture { get; set; } = "";

    /// <summary>Where the pseudo-locale files go: one "Name.culture.resx" per source.</summary>
    [Required]
    public string OutputFolder { get; set; } = "";

    public override bool Execute()
    {
        Directory.CreateDirectory(OutputFolder);
        foreach (var source in Sources)
        {
            var document = XDocument.Load(source.ItemSpec);
            foreach (var data in document.Root!.Elements("data"))
            {
                var value = data.Element("value");
                if (value != null) value.Value = Pseudo(value.Value);
                data.Element("comment")?.Remove();
            }

            var name = Path.GetFileNameWithoutExtension(source.ItemSpec) + "." + Culture + ".resx";
            document.Save(Path.Combine(OutputFolder, name));
        }

        return !Log.HasLoggedErrors;
    }

    /// <summary>The pseudo-locale form of one ICU message.</summary>
    public static string Pseudo(string message)
    {
        var text = new StringBuilder("[");
        var position = 0;
        AppendMessage(message, ref position, text, nested: false);
        var padding = (int)Math.Ceiling(message.Length * 0.4);
        text.Append(' ');
        for (var i = 0; i < padding; i++) text.Append(Filler[i % Filler.Length]);
        return text.Append(']').ToString();
    }

    // Copies message text up to the end (or, nested, up to the '}' that closes a case), accenting
    // letters and copying each {argument} through AppendArgument.
    private static void AppendMessage(string message, ref int position, StringBuilder text, bool nested)
    {
        while (position < message.Length)
        {
            var c = message[position];
            if (c == '}' && nested) return;
            if (c == '{')
            {
                AppendArgument(message, ref position, text);
                continue;
            }

            if (c == '\'' && position + 1 < message.Length && (message[position + 1] == '{' || message[position + 1] == '}'))
            {
                // Quoted literal braces: copied through to the closing quote, letters accented.
                var end = message.IndexOf('\'', position + 1);
                if (end < 0) end = message.Length - 1;
                for (; position <= end; position++) text.Append(Accent(message[position]));
                continue;
            }

            text.Append(Accent(c));
            position++;
        }
    }

    // Copies one {argument}: its name and type as they are; for plural, select and selectordinal,
    // each case's keyword as it is and its text through AppendMessage.
    private static void AppendArgument(string message, ref int position, StringBuilder text)
    {
        var header = new StringBuilder();
        var commas = 0;
        position++; // '{'
        while (position < message.Length && message[position] != '}' && !(commas == 2 && message[position] == '{'))
        {
            if (message[position] == ',') commas++;
            header.Append(message[position]);
            position++;
        }

        var parts = header.ToString().Split(',');
        var type = parts.Length > 1 ? parts[1].Trim() : "";
        var hasCases = type == "plural" || type == "select" || type == "selectordinal";
        text.Append('{').Append(header);
        if (hasCases)
        {
            while (position < message.Length && message[position] != '}')
            {
                if (message[position] == '{')
                {
                    text.Append('{');
                    position++;
                    AppendMessage(message, ref position, text, nested: true);
                    text.Append('}');
                }
                else
                {
                    text.Append(message[position]); // a case keyword, offset or space
                }

                position++;
            }
        }

        text.Append('}');
        position++; // '}'
    }

    private static char Accent(char c)
    {
        if (c >= 'A' && c <= 'Z') return Accented[c - 'A'];
        if (c >= 'a' && c <= 'z') return Accented[26 + (c - 'a')];
        return c;
    }
}
