using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using System.Windows.Data;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace Groove.Windows;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    public ObservableCollection<Track> Songs { get; } = new();
    public ObservableCollection<Album> Albums { get; } = new();
    public ObservableCollection<Playlist> Playlists { get; } = new();
    private readonly MediaPlayer _player = new();
    private Track _selectedSong = Track.Placeholder;
    private bool _isPlaying;
    private Grid? _lastContentView;
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool _draggingTonearm, _draggingVinyl;
    private bool _dragBindingsReady;
    private double _armAngle = RestAngle;
    private Point _lastVinylPoint;
    private Point _lastArmPointer;
    private const double RestAngle = -52;
    private const double OuterGrooveAngle = -16;
    private const double InnerGrooveAngle = 2;

    public Track SelectedSong { get => _selectedSong; set { _selectedSong = value; OnPropertyChanged(); OnPropertyChanged(nameof(PlaybackStatus)); } }
    public string PlaybackStatus => _isPlaying ? "PLAYING · LOCAL FILE" : "READY · STYLUS LIFTED";

    public MainWindow()
    {
        InitializeComponent();
        SelectedSong = Track.Placeholder;
        DataContext = this;
        SetTonearmAngle(RestAngle);
        _player.MediaEnded += (_, _) => Dispatcher.Invoke(LiftStylusAtEnd);
        _progressTimer.Tick += (_, _) => UpdateTonearmFromPlayback();
        Loaded += (_, _) => ConfigureTonearmHitAreas();
        Loaded += (_, _) => ApplyMatrixDisplayTheme();
        PlayerPage.IsVisibleChanged += (_, _) => ConfigureTonearmHitAreas();
        UpdateEmptyStates();
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "Audio files|*.mp3;*.wav;*.m4a;*.aac;*.wma|All files|*.*", Title = "Choose music files" };
        if (dialog.ShowDialog() != true) return;
        foreach (var path in dialog.FileNames.Where(p => !Songs.Any(s => s.Path.Equals(p, StringComparison.OrdinalIgnoreCase))))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var split = name.Split(new[] { " - ", " — " }, 2, StringSplitOptions.None);
            var artist = split.Length > 1 ? split[0].Trim() : "Unknown artist";
            var title = split.Length > 1 ? split[1].Trim() : name;
            var track = new Track(title, artist, path, ColorFor(Songs.Count));
            Songs.Add(track);
            Albums.Add(new Album(title, artist, track.Brush, track));
        }
        if (Songs.Count > 0 && SelectedSong == Track.Placeholder) SelectTrack(Songs[0]);
        UpdateEmptyStates();
    }

    private void LibraryNav_Click(object sender, RoutedEventArgs e) => ShowView(LibraryView, "LIBRARY / ALBUMS", LibraryNav);
    private void SongsNav_Click(object sender, RoutedEventArgs e) => ShowView(SongsView, "LIBRARY / SONGS", SongsNav);
    private void PlaylistsNav_Click(object sender, RoutedEventArgs e) => ShowView(PlaylistsView, "LIBRARY / PLAYLISTS", PlaylistsNav);
    private void ShowView(Grid active, string crumb, Button selected)
    {
        PlayerPage.Visibility = Visibility.Collapsed;
        _lastContentView = active;
        LibraryView.Visibility = active == LibraryView ? Visibility.Visible : Visibility.Collapsed;
        SongsView.Visibility = active == SongsView ? Visibility.Visible : Visibility.Collapsed;
        PlaylistsView.Visibility = active == PlaylistsView ? Visibility.Visible : Visibility.Collapsed;
        Crumb.Text = crumb;
        foreach (var button in new[] { LibraryNav, SongsNav, PlaylistsNav }) { button.Background = Brushes.Transparent; button.Foreground = new SolidColorBrush(Color.FromRgb(174, 180, 170)); }
        selected.Background = new SolidColorBrush(Color.FromRgb(48, 56, 47)); selected.Foreground = Brushes.White;
    }

    private void Album_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is Album album) { SelectTrack(album.Track); ShowPlayer(); } }
    private void Song_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (SongsList.SelectedItem is Track track) { SelectTrack(track); ShowPlayer(); } }
    private void SelectTrack(Track track)
    {
        if (_isPlaying) _player.Stop();
        _isPlaying = false;
        SelectedSong = track;
        if (!string.IsNullOrWhiteSpace(track.Path)) _player.Open(new Uri(track.Path));
        _progressTimer.Stop();
        SetTonearmAngle(RestAngle);
    }

    private void Tonearm_Click(object sender, RoutedEventArgs e) => ToggleStylus();
    private void ToggleStylus()
    {
        if (SelectedSong == Track.Placeholder || string.IsNullOrWhiteSpace(SelectedSong.Path)) return;
        _isPlaying = !_isPlaying;
        if (_isPlaying) { _player.Play(); _progressTimer.Start(); SetTonearmAngle(OuterGrooveAngle); }
        else { _player.Pause(); _progressTimer.Stop(); SetTonearmAngle(RestAngle); }
        OnPropertyChanged(nameof(PlaybackStatus));
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => PreviousTrack();
    private void Next_Click(object sender, RoutedEventArgs e) => NextTrack();
    private void PreviousTrack()
    {
        if (Songs.Count == 0) return;
        var i = Songs.IndexOf(SelectedSong); SelectTrack(Songs[(i <= 0 ? Songs.Count : i) - 1]);
    }
    private void NextTrack()
    {
        if (Songs.Count == 0) return;
        var i = Songs.IndexOf(SelectedSong); SelectTrack(Songs[(i + 1) % Songs.Count]);
    }

    private void ShowPlayer()
    {
        _lastContentView ??= LibraryView;
        PlayerPage.Visibility = Visibility.Visible;
    }

    private void BackFromPlayer_Click(object sender, RoutedEventArgs e) => PlayerPage.Visibility = Visibility.Collapsed;

    private void ConfigureTonearmHitAreas()
    {
        if (_dragBindingsReady || !PlayerPage.IsVisible) return;
        foreach (var canvas in FindVisualChildren<Canvas>(this).Where(c => c.RenderTransform is RotateTransform && c.Width == 720))
        {
            // Raise the physical bearing 25px: (605,110), still outside the record edge.
            // Image and transparent hitbox share this same rotation point.
            canvas.RenderTransformOrigin = new Point(0.8403, 0.1774); // (605,110) in 720×620
            // The reference image is aligned to the same bearing and stylus point as the original arm.
            foreach (var provisionalPart in canvas.Children.OfType<UIElement>().Where(x => x is System.Windows.Shapes.Line || x is Ellipse || x is System.Windows.Shapes.Rectangle))
                provisionalPart.Opacity = 0;
            var tonearmImage = new Image
            {
                Source = new BitmapImage(new Uri("pack://application:,,,/Assets/tonearm.png")),
                Width = 190,
                Height = 422,
                Stretch = Stretch.Fill,
                // The visible top cap is not the bearing. The circular bearing is 30% down this photo.
                RenderTransformOrigin = new Point(0.5, 0.30),
                RenderTransform = new RotateTransform(27)
            };
            // Image bearing centre: (605,110), outside the 438px record (right edge = 579px).
            Canvas.SetLeft(tonearmImage, 510);
            Canvas.SetTop(tonearmImage, -16);
            canvas.Children.Add(tonearmImage);
            // One generous, transparent rectangle covers the complete physical arm:
            // top assembly, circular bearing, shaft, cartridge, and stylus.
            // It uses the photo's exact internal rotation, so it stays glued to the visual.
            var armHitbox = new System.Windows.Shapes.Rectangle
            {
                Width = 215, Height = 450,
                Fill = Brushes.Transparent, Cursor = Cursors.Hand,
                // This is intentionally identical to the image transform. The previous
                // rectangle used canvas coordinates as its local rotation centre, so its
                // hit area was visibly offset from the arm.
                RenderTransformOrigin = new Point(0.5, 0.30),
                RenderTransform = new RotateTransform(27)
            };
            Canvas.SetLeft(armHitbox, 498);
            Canvas.SetTop(armHitbox, -25);
            armHitbox.MouseLeftButtonDown += Tonearm_MouseDown;
            armHitbox.MouseMove += Tonearm_MouseMove;
            armHitbox.MouseLeftButtonUp += Tonearm_MouseUp;
            canvas.Children.Add(armHitbox);
            _dragBindingsReady = true;
        }
        foreach (var vinyl in FindVisualChildren<Ellipse>(PlayerPage).Where(e => e.Width == 438))
        {
            vinyl.Cursor = Cursors.Hand;
            vinyl.MouseLeftButtonDown += Vinyl_MouseLeftButtonDown;
            vinyl.MouseMove += Vinyl_MouseMove;
            vinyl.MouseLeftButtonUp += Vinyl_MouseLeftButtonUp;
            vinyl.MouseWheel += Vinyl_MouseWheel;
        }
    }

    private void ApplyMatrixDisplayTheme()
    {
        // The existing now-playing plate becomes a physical dot-matrix module without
        // changing its placement or its data bindings.
        var display = FindVisualChildren<Border>(PlayerPage)
            .FirstOrDefault(b => b.Background is SolidColorBrush brush && brush.Color == (Color)ColorConverter.ConvertFromString("#0E1210"));
        if (display?.Child is not StackPanel content) return;

        display.Child = null;
        var plate = new Grid { ClipToBounds = true };
        var dots = new UniformGrid { Columns = 32, Rows = 8, Opacity = 0.72, IsHitTestVisible = false };
        for (var i = 0; i < 256; i++)
            dots.Children.Add(new Ellipse { Width = 2.2, Height = 2.2, Fill = new SolidColorBrush(Color.FromRgb(23, 63, 88)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        plate.Children.Add(dots);

        content.Margin = new Thickness(2, 0, 2, 0);
        foreach (var text in FindVisualChildren<TextBlock>(content))
        {
            // Load the supplied OTF from the packaged Assets folder. This bypasses
            // WPF resource-family fallback completely.
            var fontFile = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "ndot-47.otf");
            try
            {
                text.FontFamily = Fonts.GetFontFamilies(new Uri(fontFile, UriKind.Absolute)).First();
            }
            catch
            {
                // Never let optional display styling stop the player from launching.
                text.FontFamily = new FontFamily("Cascadia Mono");
            }
            text.FontWeight = FontWeights.Regular;
            text.Foreground = new SolidColorBrush(Color.FromRgb(87, 187, 255));
            text.Effect = new DropShadowEffect { Color = Color.FromRgb(46, 157, 255), BlurRadius = 22, ShadowDepth = 0, Opacity = 0.70 };
        }
        Grid.SetZIndex(content, 1);
        plate.Children.Add(content);
        display.Child = plate;
        display.Background = new SolidColorBrush(Color.FromRgb(4, 10, 16));
        display.BorderBrush = new SolidColorBrush(Color.FromRgb(41, 95, 130));
        display.BorderThickness = new Thickness(3);
        display.Padding = new Thickness(18, 15, 18, 15);
        display.Effect = new DropShadowEffect { Color = Color.FromRgb(18, 115, 195), BlurRadius = 16, ShadowDepth = 0, Opacity = 0.38 };
    }

    private void Tonearm_DragStarted(object sender, DragStartedEventArgs e)
    {
        Mouse.OverrideCursor = Cursors.Hand;
        _draggingTonearm = true;
        _isPlaying = false;
        _player.Pause();
        _progressTimer.Stop();
    }

    private void Tonearm_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!_draggingTonearm) return;
        // Use Thumb's physical mouse deltas. Absolute coordinates feed back through
        // the rotating canvas and make the arm judder under the pointer.
        var angleDelta = (-e.HorizontalChange * 0.17) + (e.VerticalChange * 0.10);
        SetTonearmAngle(Math.Clamp(_armAngle + angleDelta, RestAngle, InnerGrooveAngle + 4));
        UpdatePlaybackForArmPosition();
    }

    private void Tonearm_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_draggingTonearm) return;
        _draggingTonearm = false;
        Mouse.OverrideCursor = null;
        if (!ArmIsOnRecord()) SetTonearmAngle(RestAngle);
        OnPropertyChanged(nameof(PlaybackStatus));
    }

    private void Tonearm_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingTonearm = true;
        _isPlaying = false;
        _player.Pause();
        _progressTimer.Stop();
        _lastArmPointer = e.GetPosition(PlayerPage);
        Mouse.OverrideCursor = Cursors.Hand;
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void Tonearm_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_draggingTonearm) return;
        // The player page does not rotate, so these deltas keep the arm attached to the cursor.
        var pointer = e.GetPosition(PlayerPage);
        var dx = pointer.X - _lastArmPointer.X;
        var dy = pointer.Y - _lastArmPointer.Y;
        _lastArmPointer = pointer;
        SetTonearmAngle(Math.Clamp(_armAngle + (-dx * 0.17) + (dy * 0.10), RestAngle, InnerGrooveAngle + 4));
        UpdatePlaybackForArmPosition();
    }

    private void Tonearm_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingTonearm) return;
        _draggingTonearm = false;
        ((UIElement)sender).ReleaseMouseCapture();
        Mouse.OverrideCursor = null;
        if (!ArmIsOnRecord()) SetTonearmAngle(RestAngle);
        OnPropertyChanged(nameof(PlaybackStatus));
    }

    private bool ArmIsOnRecord()
    {
        // This is the exact groove sweep: rest is -52°, outer groove is -16°, inner groove is +2°.
        // The former test used the pre-photo pivot and prevented playback after the bearing moved.
        return _armAngle >= OuterGrooveAngle - 3 && _armAngle <= InnerGrooveAngle + 4;
    }

    private void UpdatePlaybackForArmPosition()
    {
        if (ArmIsOnRecord())
        {
            if (!_isPlaying)
            {
                var progress = Math.Clamp((_armAngle - OuterGrooveAngle) / (InnerGrooveAngle - OuterGrooveAngle), 0, 1);
                if (_player.NaturalDuration.HasTimeSpan) _player.Position = TimeSpan.FromMilliseconds(_player.NaturalDuration.TimeSpan.TotalMilliseconds * progress);
                _isPlaying = true; _player.Play(); _progressTimer.Start();
            }
        }
        else if (_isPlaying)
        {
            _isPlaying = false;
            _player.Pause();
            _progressTimer.Stop();
        }
    }

    private void Vinyl_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Ellipse vinyl || !_player.NaturalDuration.HasTimeSpan) return;
        _draggingVinyl = true;
        Mouse.OverrideCursor = Cursors.Hand;
        _lastVinylPoint = e.GetPosition(vinyl);
        vinyl.CaptureMouse();
        e.Handled = true;
    }

    private void Vinyl_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_draggingVinyl || sender is not Ellipse vinyl || !_player.NaturalDuration.HasTimeSpan) return;
        var point = e.GetPosition(vinyl);
        var delta = point.X - _lastVinylPoint.X;
        _lastVinylPoint = point;
        var duration = _player.NaturalDuration.TimeSpan.TotalMilliseconds;
        var position = Math.Clamp(_player.Position.TotalMilliseconds + (delta * duration / 320), 0, duration);
        _player.Position = TimeSpan.FromMilliseconds(position);
        SetTonearmAngle(OuterGrooveAngle + ((position / duration) * (InnerGrooveAngle - OuterGrooveAngle)));
    }

    private void Vinyl_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingVinyl || sender is not Ellipse vinyl) return;
        _draggingVinyl = false;
        Mouse.OverrideCursor = null;
        vinyl.ReleaseMouseCapture();
    }

    private void Vinyl_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_player.NaturalDuration.HasTimeSpan) return;
        var duration = _player.NaturalDuration.TimeSpan.TotalMilliseconds;
        var position = Math.Clamp(_player.Position.TotalMilliseconds + ((e.Delta / 120d) * duration * 0.02), 0, duration);
        _player.Position = TimeSpan.FromMilliseconds(position);
        e.Handled = true;
    }

    private void UpdateTonearmFromPlayback()
    {
        if (_draggingTonearm || _draggingVinyl || !_isPlaying || !_player.NaturalDuration.HasTimeSpan) return;
        var duration = _player.NaturalDuration.TimeSpan.TotalMilliseconds;
        if (duration <= 0) return;
        var progress = Math.Clamp(_player.Position.TotalMilliseconds / duration, 0, 1);
        SetTonearmAngle(OuterGrooveAngle + (progress * (InnerGrooveAngle - OuterGrooveAngle)));
    }

    private void LiftStylusAtEnd()
    {
        _isPlaying = false;
        _progressTimer.Stop();
        SetTonearmAngle(RestAngle);
        OnPropertyChanged(nameof(PlaybackStatus));
    }

    private void SetTonearmAngle(double angle)
    {
        _armAngle = angle;
        PlayerTonearmAngle.Angle = angle;
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        var dx = b.X - a.X; var dy = b.Y - a.Y;
        var denominator = (dx * dx) + (dy * dy);
        var t = denominator == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / denominator, 0, 1);
        var x = a.X + (t * dx); var y = a.Y + (t * dy);
        return Math.Sqrt(((p.X - x) * (p.X - x)) + ((p.Y - y) * (p.Y - y)));
    }

    private static Point RotatePoint(Point point, Point pivot, double degrees)
    {
        var radians = degrees * Math.PI / 180;
        var x = point.X - pivot.X; var y = point.Y - pivot.Y;
        return new Point(pivot.X + (x * Math.Cos(radians)) - (y * Math.Sin(radians)), pivot.Y + (x * Math.Sin(radians)) + (y * Math.Cos(radians)));
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result) yield return result;
            foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
        }
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = VisualTreeHelper.GetParent(child);
        while (current is not null)
        {
            if (current is T parent) return parent;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void NewPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var n = Playlists.Count + 1;
        Playlists.Add(new Playlist($"New playlist {n}", 0));
        UpdateEmptyStates();
    }

    private void UpdateEmptyStates()
    {
        var hasMusic = Songs.Count > 0;
        EmptyLibrary.Visibility = hasMusic ? Visibility.Collapsed : Visibility.Visible;
        EmptySongs.Visibility = hasMusic ? Visibility.Collapsed : Visibility.Visible;
        LibraryCount.Text = hasMusic ? $"{Songs.Count} local tracks\non this PC" : "No local music yet";
        EmptyPlaylists.Visibility = Playlists.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private static Brush ColorFor(int index)
    {
        var colors = new[] { "#BD3C80", "#4B8CA2", "#8E55AC", "#C56A38", "#738F43", "#C13C54", "#3C717E", "#967354" };
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[index % colors.Length]));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public class Track
{
    public static Track Placeholder { get; } = new("NO TRACK LOADED", "Import local music to begin", "", Brushes.DimGray);
    public Track(string title, string artist, string path, Brush brush) { Title = title; Artist = artist; Path = path; Brush = brush; }
    public string Title { get; } public string Artist { get; } public string Path { get; } public Brush Brush { get; }
}
public class Album { public Album(string name, string artist, Brush brush, Track track) { Name = name; Artist = artist; Brush = brush; Track = track; } public string Name { get; } public string Artist { get; } public Brush Brush { get; } public Track Track { get; } }
public record Playlist(string Name, int Count);
