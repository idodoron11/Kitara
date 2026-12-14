using System.Diagnostics;

namespace Kitara.Platform;

/// <summary>Starting Kitara again, from the same executable with the same arguments (a restart).</summary>
public static class Relaunch
{
    /// <summary>
    /// Starts a new Kitara like this one. Call it only once this one has released what a second
    /// Kitara would wait for (the <b>Library</b>'s lock and the settings files), so after shutdown.
    /// </summary>
    public static void StartAgain()
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("The running executable's path is unknown.");
        using var process = Process.Start(StartInfo(path, Environment.GetCommandLineArgs()[1..]));
    }

    /// <summary>How to start the executable at <paramref name="executable"/> with <paramref name="arguments"/>, each passed as is.</summary>
    public static ProcessStartInfo StartInfo(string executable, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }
}
