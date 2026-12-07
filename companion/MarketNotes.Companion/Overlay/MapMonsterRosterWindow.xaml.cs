using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MarketNotes.Companion.Overlay;

public partial class MapMonsterRosterWindow : Window
{
    private const double ArtSize = 120;

    private static readonly Brush BodyText = Freeze(new SolidColorBrush(Color.FromRgb(0x3F, 0x2E, 0x27)));
    private static readonly Brush MutedText = Freeze(new SolidColorBrush(Color.FromRgb(0x6B, 0x53, 0x44)));
    private static readonly Brush EmphasisText = Freeze(new SolidColorBrush(Color.FromRgb(0x5C, 0x24, 0x1C)));
    private static readonly Brush CardFill = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xF6, 0xEC)));
    private static readonly Brush CardLine = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0xD2, 0xBC)));
    private static readonly Brush HeaderFill = Freeze(new SolidColorBrush(Color.FromRgb(0x2B, 0x24, 0x22)));
    private static readonly Brush HeaderText = Freeze(new SolidColorBrush(Color.FromRgb(0xF4, 0xEB, 0xDE)));
    private static readonly Brush ArtMatte = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0xDF, 0xCF)));
    private static readonly Brush LevelFill = Freeze(new SolidColorBrush(Color.FromRgb(0x9E, 0x34, 0x2C)));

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
            : $"{mobs.Count} monster{(mobs.Count == 1 ? "" : "s")} · high level first · Ctrl+Shift+X closes.";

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

        var body = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        body.Children.Add(TitleRow(mob));
        body.Children.Add(StatsBlock(mob));
        body.Children.Add(TraitsBlock(mob));
        body.Children.Add(DropsBlock(mob));
        root.Children.Add(body);

        return new Border
        {
            Background = CardFill,
            BorderBrush = CardLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
            Child = root,
        };
    }

    private static UIElement TitleRow(MobInfo mob)
    {
        var row = new DockPanel { LastChildFill = true };
        var level = new Border
        {
            Background = LevelFill,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = $"Lv {mob.Level}",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = HeaderText,
            },
        };
        DockPanel.SetDock(level, Dock.Left);
        row.Children.Add(level);
        row.Children.Add(new TextBlock
        {
            Text = mob.Name,
            FontFamily = new FontFamily("Georgia"),
            FontSize = 17,
            Foreground = EmphasisText,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    private static UIElement Art(int mobId)
    {
        var frame = new Border
        {
            Width = ArtSize,
            Height = ArtSize,
            Background = ArtMatte,
            CornerRadius = new CornerRadius(8),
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
                MaxWidth = ArtSize - 8,
                MaxHeight = ArtSize - 8,
            };
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = MobCatalog.ArtUri(mobId);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.DecodePixelWidth = (int)(ArtSize * 2);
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
                FontSize = 22,
            };
        }

        return frame;
    }

    private static UIElement StatsBlock(MobInfo mob)
    {
        var culture = CultureInfo.InvariantCulture;
        var stack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(StatPrimary($"HP {mob.Hp.ToString("N0", culture)}", $"EXP {mob.Exp.ToString("N0", culture)}"));
        stack.Children.Add(StatSecondary(
            $"Weapon ATT {mob.Pad.ToString("N0", culture)}",
            $"Magic ATT {mob.Mad.ToString("N0", culture)}"));
        stack.Children.Add(StatSecondary(
            $"Weapon Def {mob.Pdd.ToString("N0", culture)}",
            $"Magic Def {mob.Mdd.ToString("N0", culture)}"));
        stack.Children.Add(StatSecondary(
            $"Accuracy {mob.Acc.ToString("N0", culture)}",
            $"Avoidability {mob.Eva.ToString("N0", culture)}"));
        return stack;
    }

    private static UIElement StatPrimary(string left, string right) =>
        StatLine(left, right, EmphasisText, FontWeights.SemiBold, 13, 2);

    private static UIElement StatSecondary(string left, string right) =>
        StatLine(left, right, BodyText, FontWeights.Normal, 12, 1);

    private static UIElement StatLine(
        string left,
        string right,
        Brush brush,
        FontWeight weight,
        double size,
        double top)
    {
        var grid = new Grid { Margin = new Thickness(0, top, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var leftBlock = new TextBlock
        {
            Text = left,
            Foreground = brush,
            FontWeight = weight,
            FontSize = size,
            TextWrapping = TextWrapping.Wrap,
        };
        var rightBlock = new TextBlock
        {
            Text = right,
            Foreground = brush,
            FontWeight = weight,
            FontSize = size,
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(leftBlock, 0);
        Grid.SetColumn(rightBlock, 1);
        grid.Children.Add(leftBlock);
        grid.Children.Add(rightBlock);
        return grid;
    }

    private static UIElement TraitsBlock(MobInfo mob)
    {
        var traits = MobTraits.Lines(mob);
        if (traits.Count == 0) return new UIElement();
        return new TextBlock
        {
            Text = string.Join(" · ", traits),
            FontWeight = FontWeights.SemiBold,
            Foreground = EmphasisText,
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
    }

    private static UIElement DropsBlock(MobInfo mob)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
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
        var limit = Math.Min(drops.Count, 28);
        for (var i = 0; i < limit; i++)
        {
            list.Children.Add(DropRow(drops[i]));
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

    private static UIElement DropRow(MobDropRow drop)
    {
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 2, 0, 2) };
        var icon = DropIcon(drop);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock
        {
            Text = MobDrops.Line(drop),
            TextWrapping = TextWrapping.Wrap,
            Foreground = BodyText,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        });
        return row;
    }

    private static UIElement DropIcon(MobDropRow drop)
    {
        const double size = 28;
        var frame = new Border
        {
            Width = size,
            Height = size,
            Background = ArtMatte,
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Top,
        };

        if (drop.Meso || drop.ItemId <= 0)
        {
            frame.Child = MesoGlyph();
            return frame;
        }

        var image = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = size - 2,
            MaxHeight = size - 2,
        };
        image.ImageFailed += (_, _) => frame.Child = MissingGlyph();
        try
        {
            var uri = MobCatalog.ItemIconUri(drop.ItemId);
            if (uri == null)
            {
                frame.Child = MissingGlyph();
                return frame;
            }

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            // Async load so a long drop list does not freeze the roster open.
            bitmap.CacheOption = BitmapCacheOption.OnDemand;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.DecodePixelWidth = (int)(size * 2);
            bitmap.EndInit();
            image.Source = bitmap;
            frame.Child = image;
        }
        catch
        {
            frame.Child = MissingGlyph();
        }

        return frame;
    }

    private static UIElement MesoGlyph() => new TextBlock
    {
        Text = "M",
        FontWeight = FontWeights.Bold,
        FontSize = 13,
        Foreground = LevelFill,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static UIElement MissingGlyph() => new TextBlock
    {
        Text = "·",
        FontSize = 16,
        Foreground = MutedText,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
