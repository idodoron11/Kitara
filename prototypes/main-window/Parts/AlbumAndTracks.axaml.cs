using Avalonia.Controls;
namespace KitaraProto;
public partial class AlbumAndTracks : UserControl
{
    public AlbumAndTracks() => InitializeComponent();
    public void SetAlbums(IEnumerable<Album> albums)
    {
        var groups = new List<ArtistGroup>();
        foreach (var g in albums.GroupBy(a => a.AlbumArtist).OrderBy(g => FakeLibrary.SortKey(g.Key)))
        {
            var ag = new ArtistGroup { Name = g.Key };
            ag.Albums.AddRange(g);
            groups.Add(ag);
        }
        Items.ItemsSource = groups;
    }
}
