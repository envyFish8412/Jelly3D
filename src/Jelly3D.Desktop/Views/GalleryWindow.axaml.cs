using System.IO;
using System.Linq;
using Avalonia.Controls;

namespace Jelly3D.Desktop.Views
{
    public partial class GalleryWindow : Window
    {
        readonly MainWindow _owner;

        public GalleryWindow() { InitializeComponent(); }

        public GalleryWindow(MainWindow owner)
        {
            _owner = owner;
            InitializeComponent();

            var curItems = _owner.Gallery.Entries.Select((e, i) => $"{i + 1}. {e.Item.DisplayName}").ToList();
            CurrentList.ItemsSource = curItems;
            CurrentList.SelectedIndex = _owner.Gallery.ShownIndex;
            CurrentList.DoubleTapped += (_, _) =>
            {
                if (CurrentList.SelectedIndex >= 0)
                    _ = _owner.Gallery.ShowAsync(CurrentList.SelectedIndex, 0);
            };

            var favs = _owner.Albums.Favorites.Where(File.Exists).ToList();
            FavList.ItemsSource = favs.Select(Path.GetFileName).ToList();
            FavList.DoubleTapped += (_, _) =>
            {
                if (FavList.SelectedIndex >= 0 && FavList.SelectedIndex < favs.Count)
                    _owner.OpenPaths(new[] { favs[FavList.SelectedIndex] });
            };

            var recent = _owner.History.Items.Where(h => File.Exists(h.Path)).ToList();
            RecentList.ItemsSource = recent.Select(h => $"{h.Name}  ({h.Time:MM-dd HH:mm})").ToList();
            RecentList.DoubleTapped += (_, _) =>
            {
                if (RecentList.SelectedIndex >= 0 && RecentList.SelectedIndex < recent.Count)
                    _owner.OpenPaths(new[] { recent[RecentList.SelectedIndex].Path });
            };
        }
    }
}
