using System.Text;

namespace Kitara.Playback;

/// <summary>Why a name can't be given to an <b>Equaliser preset</b>.</summary>
public enum PresetNameProblem
{
    None,

    /// <summary>There is nothing but spaces.</summary>
    Empty,

    /// <summary>It has a character that file names can't have on every system.</summary>
    Character,

    /// <summary>It begins with a dot, which hides a file on macOS and Linux, or ends with one, which Windows drops.</summary>
    Dot,

    /// <summary>It is one of the preset list's own entries, or a name that Windows keeps for devices.</summary>
    Reserved,

    TooLong,
}

/// <summary>
/// The rules for the names of the user's own <b>Equaliser presets</b>. A name is also the file's, so what one of the
/// systems doesn't allow is refused on all of them: a preset file can then be copied to any other computer.
/// </summary>
public static class EqualiserPresetName
{
    /// <summary>The preset list's entries that are no presets, as preset files of other programs know them too.</summary>
    private static readonly string[] ListEntries = ["Manual", "Auto-Select by Genre"];

    private static readonly string[] Devices =
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", .. from port in new[] { "COM", "LPT" } from number in "0123456789¹²³" select port + number];

    /// <summary>In bytes. File systems allow 255, encrypted ones less, and the extension is part of it.</summary>
    private const int Longest = 120;

    /// <summary>The name as it is stored: without spaces around it, with a space for each control character that was pasted into it, and with one form for letters that Unicode can write in two ways.</summary>
    public static string Tidy(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = string.Concat(name.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        try
        {
            return name.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return name; // half a character: Check refuses it
        }
    }

    /// <summary>What is wrong with a name as <see cref="Tidy"/> gives it.</summary>
    public static PresetNameProblem Check(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0) return PresetNameProblem.Empty;
        if (name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) || name.EnumerateRunes().Any(rune => rune == Rune.ReplacementChar)) return PresetNameProblem.Character;
        if (name[0] == '.' || name[^1] == '.') return PresetNameProblem.Dot;
        if (IsListEntry(name) || Devices.Contains(name.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase)) return PresetNameProblem.Reserved;
        return Encoding.UTF8.GetByteCount(name) > Longest ? PresetNameProblem.TooLong : PresetNameProblem.None;
    }

    internal static bool IsListEntry(string name) => ListEntries.Contains(name, StringComparer.OrdinalIgnoreCase);
}
