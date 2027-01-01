namespace Kitara.Audio.Tests;

/// <summary>How long disks are waited for, without waiting.</summary>
public sealed class DiskPatienceTests
{
    private static readonly TimeSpan Each = TimeSpan.FromMilliseconds(300);

    private readonly DiskPatience _patience = new(Each);
    private readonly List<double> _waits = []; // in ms

    private bool Wait(bool answers, TimeSpan? atMost = null) => _patience.Wait(
        time =>
        {
            _waits.Add(time.TotalMilliseconds);
            return answers;
        },
        atMost);

    [Fact]
    public void Each_wait_has_the_whole_patience_or_what_it_is_worth()
    {
        Assert.False(Wait(answers: false));
        Assert.False(Wait(answers: false, _patience.Part(10)));
        Assert.True(Wait(answers: true));
        Assert.Equal([300, 30, 300], _waits);
    }

    [Fact]
    public void While_closing_all_waits_in_vain_last_together_no_longer_than_one()
    {
        Wait(answers: false);
        _patience.BeginToClose();
        _waits.Clear();

        for (var i = 0; i < 4; i++) Wait(answers: false, TimeSpan.FromMilliseconds(80));
        _patience.BeginToClose(); // said twice, it is no second patience
        for (var i = 0; i < 100; i++) Wait(answers: false);

        Assert.Equal([80, 80, 80, 60], _waits.Take(4));
        Assert.Equal(300, _waits.Sum());
    }

    [Fact]
    public void A_new_one_has_the_same_limit_for_all_its_waits_together_whatever_was_waited_before()
    {
        _patience.BeginToClose();
        Wait(answers: false);
        var waits = new WaitsInVain(_patience);

        var anew = _patience.Anew();
        for (var i = 0; i < 3; i++) anew.Wait(_ => false, TimeSpan.FromMilliseconds(200));

        Assert.Equal([200, 100, 0], waits.Each);
    }

    [Fact]
    public void One_under_way_as_closing_begins_is_the_last()
    {
        _patience.Wait(_ =>
        {
            _patience.BeginToClose();
            return false;
        });

        Wait(answers: false);

        Assert.Equal([0], _waits);
    }

    [Fact]
    public void A_disk_that_works_is_waited_for_as_ever_while_closing()
    {
        _patience.BeginToClose();
        for (var i = 0; i < 10; i++) Assert.True(Wait(answers: true));
        Assert.All(_waits, wait => Assert.Equal(300, wait));
    }

    [Fact]
    public void Without_a_limit_there_is_none_while_closing_either()
    {
        var endless = new DiskPatience(Timeout.InfiniteTimeSpan);
        endless.BeginToClose();
        var times = new List<TimeSpan>();
        for (var i = 0; i < 2; i++) endless.Wait(time => { times.Add(time); return false; }, endless.Part(10));
        Assert.All(times, time => Assert.Equal(Timeout.InfiniteTimeSpan, time));
    }
}
