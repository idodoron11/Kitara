namespace Kitara.App.Tests;

/// <summary>Stands in for the desktop's exit, which would end the tests' UI thread: notes what was asked for.</summary>
public sealed class FakeApplicationExit : IApplicationExit
{
    /// <summary>"exit" or "restart" for each request, in order.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>What an exit or a restart does besides being noted, such as closing the windows; nothing by default.</summary>
    public Action? OnExit { get; set; }

    public bool IsRestarting { get; private set; }

    public void Exit()
    {
        Calls.Add("exit");
        OnExit?.Invoke();
    }

    public void Restart()
    {
        Calls.Add("restart");
        IsRestarting = true;
        OnExit?.Invoke();
    }
}
