using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MarketNotes.Companion.Overlay;

public partial class HoverCardWindow : Window
{
    private static readonly Brush HeaderFill = Freeze(new SolidColorBrush(Color.FromRgb(0x2B, 0x24, 0x22)));
    private static readonly Brush HeaderText = Freeze(new SolidColorBrush(Color.FromRgb(0xF4, 0xEB, 0xDE)));
    private static readonly Brush BodyText = Freeze(new SolidColorBrush(Color.FromRgb(0x3F, 0x2E, 0x27)));
    private static readonly Brush MutedText = Freeze(new SolidColorBrush(Color.FromRgb(0x6B, 0x53, 0x44)));
    private static readonly Brush TrackFill = Freeze(new SolidColorBrush(Color.FromRgb(0xE4, 0xD7, 0xC3)));
    private static readonly Brush NeedleFill = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0x7A, 0x2C)));
    private static readonly Brush EmphasisText = Freeze(new SolidColorBrush(Color.FromRgb(0x5C, 0x24, 0x1C)));
    private static readonly Brush RowLine = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0xD2, 0xBC)));

    private Action<string>? _toggle;
    private Action<int>? _selectMatch;
    private HoverCardView? _view;

    public HoverCardWindow()
    {
        InitializeComponent();
        OverlayChrome.ToolWindow(this);
        if (TryFindResource("OutlineButton") is Style style)
        {
            PrevMatchButton.Style = style;
            NextMatchButton.Style = style;
        }
    }

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    public double BodyHeight
    {
        get
        {
            UpdateLayout();
            if (ActualHeight > 1) return ActualHeight;
            Measure(new Size(340, 1600));
            return Math.Max(1, DesiredSize.Height);
        }
    }

    public void Show(HoverCardView card, Action<string> toggle, Action<int>? selectMatch = null)
    {
        _toggle = toggle;
        _selectMatch = selectMatch;
        _view = card;
        ItemTitle.Text = card.ItemName;
        PinBadge.Visibility = card.Pinned ? Visibility.Visible : Visibility.Collapsed;
        BindMatches(card);
        SectionsHost.Children.Clear();
        foreach (var section in card.Sections)
        {
            SectionsHost.Children.Add(SectionBlock(section));
        }
    }

    public void MoveTo(int screenX, int screenY)
    {
        OverlayChrome.Move(this, screenX, screenY);
        if (!IsVisible) Show();
    }

    private void BindMatches(HoverCardView card)
    {
        if (!card.IsMonster || card.Matches.Count <= 1)
        {
            MatchBar.Visibility = Visibility.Collapsed;
            return;
        }

        MatchBar.Visibility = Visibility.Visible;
        var index = Math.Clamp(card.SelectedMatch, 0, card.Matches.Count - 1);
        var choice = card.Matches[index];
        MatchLabel.Text = choice.Confidence is int percent
            ? $"{choice.Name} · {percent}% · {index + 1}/{card.Matches.Count}"
            : $"{choice.Name} · {index + 1}/{card.Matches.Count}";
    }

    private void PrevMatch_Click(object sender, RoutedEventArgs e) => StepMatch(-1);

    private void NextMatch_Click(object sender, RoutedEventArgs e) => StepMatch(1);

    private void StepMatch(int delta)
    {
        if (_view == null || _view.Matches.Count <= 1 || _selectMatch == null) return;
        var count = _view.Matches.Count;
        var next = (_view.SelectedMatch + delta) % count;
        if (next < 0) next += count;
        _selectMatch(next);
    }

    private UIElement SectionBlock(HoverSectionView section)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        stack.Children.Add(SectionHeader(section.Title));

        UIElement body;
        if (section.Stats.Count > 0)
        {
            body = StatsTable(section.Stats);
        }
        else
        {
            var lines = new StackPanel();
            foreach (var line in section.Lines)
            {
                lines.Children.Add(new TextBlock
                {
                    Text = line.Text,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0),
                    Foreground = line.Emphasis ? EmphasisText : BodyText,
                    FontWeight = line.Emphasis ? FontWeights.SemiBold : FontWeights.Normal,
                });
            }

            body = lines;
        }

        if (section.ScrollBody)
        {
            stack.Children.Add(new ScrollViewer
            {
                MaxHeight = 220,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = body,
            });
        }
        else
        {
            stack.Children.Add(body);
        }

        if (section.Trend.Count >= 2) stack.Children.Add(Spark(section.Trend));
        if (section.CanExpand)
        {
            var button = new Button
            {
                Content = section.ExpandLabel,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(8, 2, 8, 2),
                Tag = section.Id,
            };
            if (TryFindResource("OutlineButton") is Style style) button.Style = style;
            button.Click += (_, _) => _toggle?.Invoke((string)button.Tag);
            stack.Children.Add(button);
        }

        return stack;
    }

    private static UIElement SectionHeader(string title)
    {
        return new Border
        {
            Background = HeaderFill,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 0, 0, 4),
            Child = new TextBlock
            {
                Text = title,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = HeaderText,
            },
        };
    }

    private static UIElement StatsTable(IReadOnlyList<GearStatRow> rows)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddCell(grid, 0, 0, HeaderLabel("Stat"));
        AddCell(grid, 0, 1, HeaderLabel("Range"));
        AddCell(grid, 0, 2, HeaderLabel("Roll"));
        AddCell(grid, 0, 3, HeaderLabel("Average"));

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var index = i + 1;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (i > 0)
            {
                var rule = new Border
                {
                    BorderBrush = RowLine,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Margin = new Thickness(0, 2, 0, 0),
                };
                Grid.SetRow(rule, index);
                Grid.SetColumnSpan(rule, 4);
                grid.Children.Add(rule);
            }

            AddCell(grid, index, 0, Cell(row.Stat, BodyText));
            AddCell(grid, index, 1, Cell(row.Range, BodyText));
            AddCell(grid, index, 2, NeedleBar(row.Needle, row.Rolled));
            AddCell(grid, index, 3, AverageCell(row));
        }

        return grid;
    }

    private static TextBlock HeaderLabel(string text) => new()
    {
        Text = text,
        FontSize = 10,
        Foreground = MutedText,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 0, 4, 2),
    };

    private static TextBlock Cell(string text, Brush brush) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = brush,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 4, 4, 4),
        TextWrapping = TextWrapping.Wrap,
    };

    private static UIElement AverageCell(GearStatRow row)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4),
        };
        panel.Children.Add(new TextBlock
        {
            Text = row.Average.ToString(CultureInfo.InvariantCulture),
            FontSize = 12,
            Foreground = BodyText,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!string.IsNullOrEmpty(row.Delta))
        {
            panel.Children.Add(new TextBlock
            {
                Text = " " + row.Delta,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = EmphasisText,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        return panel;
    }

    private static UIElement NeedleBar(double needle, int? rolled)
    {
        const double width = 88;
        const double height = 12;
        var canvas = new Canvas
        {
            Width = width,
            Height = height,
            Margin = new Thickness(0, 5, 4, 5),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = rolled is int value ? value.ToString(CultureInfo.InvariantCulture) : "Roll unknown",
        };
        canvas.Children.Add(new Rectangle
        {
            Width = width,
            Height = height,
            RadiusX = 3,
            RadiusY = 3,
            Fill = TrackFill,
        });
        var mid = width / 2;
        canvas.Children.Add(new Line
        {
            X1 = mid,
            X2 = mid,
            Y1 = 1,
            Y2 = height - 1,
            Stroke = MutedText,
            StrokeThickness = 1,
            Opacity = 0.45,
        });
        var x = 3 + (width - 6) * Math.Clamp(needle, 0, 1);
        canvas.Children.Add(new Rectangle
        {
            Width = 3,
            Height = height - 2,
            Fill = NeedleFill,
            RadiusX = 1,
            RadiusY = 1,
        });
        Canvas.SetLeft(canvas.Children[^1], x - 1.5);
        Canvas.SetTop(canvas.Children[^1], 1);
        return canvas;
    }

    private static void AddCell(Grid grid, int row, int column, UIElement child)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    private static UIElement Spark(IReadOnlyList<double> trend)
    {
        const double width = 308;
        const double height = 36;
        var canvas = new Canvas
        {
            Width = width,
            Height = height,
            Margin = new Thickness(0, 6, 0, 0),
        };
        canvas.Children.Add(new Rectangle
        {
            Width = width,
            Height = height,
            Fill = new SolidColorBrush(Color.FromRgb(0xF0, 0xE6, 0xD4)),
            RadiusX = 4,
            RadiusY = 4,
        });
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x9E, 0x34, 0x2C)),
            StrokeThickness = 1.6,
        };
        var last = Math.Max(1, trend.Count - 1);
        for (var i = 0; i < trend.Count; i++)
        {
            var x = 6 + (width - 12) * i / last;
            var y = 6 + (height - 12) * (1 - Math.Clamp(trend[i], 0, 1));
            line.Points.Add(new Point(x, y));
        }

        canvas.Children.Add(line);
        return canvas;
    }
}
