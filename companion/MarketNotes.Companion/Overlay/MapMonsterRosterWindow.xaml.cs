using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MarketNotes.Companion.Overlay;

public partial class MapMonsterRosterWindow : Window
{
    private static readonly Brush BodyText = Freeze(new SolidColorBrush(Color.FromRgb(0x3F, 0x2E, 0x27)));
    private static readonly Brush MutedText = Freeze(new SolidColorBrush(Color.FromRgb(0x6B, 0x53, 0x44)));
    private static readonly Brush EmphasisText = Freeze(new SolidColorBrush(Color.FromRgb(0x5C, 0x24, 0x1C)));
    private static readonly Brush CardFill = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xF6, 0xEC)));
    private static readonly Brush CardLine = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0xD2, 0xBC)));
    private static readonly Brush HeaderFill = Freeze(new SolidColorBrush(Color.FromRgb(0x2B, 0x24, 0x22)));
    private static readonly Brush HeaderText = Freeze(new SolidColorBrush(Color.FromRgb(0xF4, 0xEB, 0xDE)));
    private static readonly Brush ArtMatte = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0xDF, 0xCF)));

    public event Action? CloseRequested;

    public MapMonsterRosterWindow()
    {
        InitializeComponent();
        OverlayChrome.ToolWindow(this);
    }

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    public void MoveTo(int screenX, int screenY) => OverlayChrome.Move(this, screenX, screenY);

    public void ShowRoster(string? mapName, int? mapId, IReadOnlyList<MobInfo> mobs)
    {
        if (string.IsNullOrWhiteSpace(mapName) && mapId == null)
        {
            MapTitle.Text = "No map yet";
            HintText.Text = "Start share so the minimap name can be read, then press Ctrl+Shift+X again.";
            RosterHost.Children.Clear();
            RosterHost.Children.Add(Empty("Waiting for a hunting map."));
            if (!IsVisible) Show();
            return;
        }

        var label = string.IsNullOrWhiteSpace(mapName) ? $"Map {mapId}" : mapName.Trim();
        MapTitle.Text = mapId is int id ? $"{label} · {id}" : label;
        HintText.Text = mobs.Count == 0
            ? "No catalog monsters list this map on their maps[] yet."
            : $"{mobs.Count} monster{(mobs.Count == 1 ? "" : "s")} · Ctrl+Shift+X closes.";

        RosterHost.Children.Clear();
        if (mobs.Count == 0)
        {
            RosterHost.Children.Add(Empty("Nothing in the catalog for this map."));
        }
        else
        {
            foreach (var mob in mobs)
            {
                RosterHost.Children.Add(MobCard(mob));
            }
        }

        if (!IsVisible) Show();
    }

    private static UIElement Empty(string text) => new TextBlock
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = MutedText,
        Margin = new Thickness(0, 8, 0, 0),
    };

    private static UIElement MobCard(MobInfo mob)
    {
        var root = new DockPanel { LastChildFill = true };
        var art = Art(mob.Id);
        DockPanel.SetDock(art, Dock.Left);
        root.Children.Add(art);

        var body = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        body.Children.Add(new TextBlock
        {
            Text = mob.Name,
            FontFamily = new FontFamily("Georgia"),
            FontSize = 15,
            Foreground = EmphasisText,
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(StatLine(mob));
        body.Children.Add(Flags(mob));
        body.Children.Add(DropsBlock(mob));
        root.Children.Add(body);

        return new Border
        {
            Background = CardFill,
            BorderBrush = CardLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 10),
            Child = root,
        };
    }

    private static UIElement Art(int mobId)
    {
        var frame = new Border
        {
            Width = 72,
            Height = 72,
            Background = ArtMatte,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Top,
        };

        try
        {
            var image = new Image
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 68,
                MaxHeight = 68,
            };
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = MobCatalog.ArtUri(mobId);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.EndInit();
            image.Source = bitmap;
            frame.Child = image;
        }
        catch
        {
            frame.Child = new TextBlock
            {
                Text = "?",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = MutedText,
                FontSize = 18,
            };
        }

        return frame;
    }

    private static UIElement StatLine(MobInfo mob)
    {
        var culture = CultureInfo.InvariantCulture;
        var text =
            $"Lv {mob.Level} · HP {mob.Hp.ToString("N0", culture)} · EXP {mob.Exp.ToString("N0", culture)} · " +
            $"ATT {mob.Pad}/{mob.Mad} · Avoid {mob.Eva} · Acc {mob.Acc} · Def {mob.Pdd}/{mob.Mdd}";
        return new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = BodyText,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
        };
    }

    private static UIElement Flags(MobInfo mob)
    {
        if (!mob.Boss && !mob.Undead) return new UIElement();
        var bits = new List<string>();
        if (mob.Boss) bits.Add("Boss");
        if (mob.Undead) bits.Add("Undead");
        return new TextBlock
        {
            Text = string.Join(" · ", bits),
            FontWeight = FontWeights.SemiBold,
            Foreground = EmphasisText,
            Margin = new Thickness(0, 2, 0, 0),
            FontSize = 11,
        };
    }

    private static UIElement DropsBlock(MobInfo mob)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(new Border
        {
            Background = HeaderFill,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = "Possible drops",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = HeaderText,
            },
        });

        var drops = MobDrops.For(mob);
        if (drops.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "No drop table in the catalog.",
                Foreground = MutedText,
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
            });
            return stack;
        }

        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        var limit = Math.Min(drops.Count, 24);
        for (var i = 0; i < limit; i++)
        {
            list.Children.Add(new TextBlock
            {
                Text = MobDrops.Line(drops[i]),
                TextWrapping = TextWrapping.Wrap,
                Foreground = BodyText,
                FontSize = 12,
                Margin = new Thickness(0, 1, 0, 0),
            });
        }

        if (drops.Count > limit)
        {
            list.Children.Add(new TextBlock
            {
                Text = $"+{drops.Count - limit} more in the catalog",
                Foreground = MutedText,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
            });
        }

        stack.Children.Add(list);
        return stack;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
