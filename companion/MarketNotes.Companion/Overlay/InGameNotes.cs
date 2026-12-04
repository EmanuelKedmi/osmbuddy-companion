using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MarketNotes.Companion.Capture;
using MarketNotes.Companion.Scanning;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// The notes panel, the item hover card, and the map monster roster. Overlay
/// windows sit on the client so a click on the game does not land on them.
/// Ctrl+Shift+M toggles Notes; Ctrl+Shift+X toggles monsters for the current map.
/// </summary>
public sealed class InGameNotes : IDisposable
{
    private const int HotkeyId = 0x4D4E;
    private const int RosterHotkeyId = 0x4D58;
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint VkM = 0x4D;
    private const uint VkX = 0x58;

    private readonly InGameUi _ui = new();
    private readonly HoverMarket _market;
    private readonly MarketFeed _feed = new();
    private readonly NotesPanelWindow _panel = new();
    private readonly HoverCardWindow _card = new();
    private readonly MapMonsterRosterWindow _roster = new();
    private readonly DispatcherTimer _timer;
    private HwndSource? _hook;
    private IntPtr _ownerHwnd;
    private ShareSource? _share;
    private bool _sharing;
    private bool _bound;
    private bool _placing;
    private bool _disposed;
    private bool _rosterOpen;
    private PixelRect? _anchor;
    private PixelRect? _titleAt;
    private int? _titleHash;
    private int _inkScale = 1;
    private int _hitCursorX;
    private int _hitCursorY;
    private int _misses;
    private int _sampleId;
    private readonly NameHold _names = new();
    private string? _title;
    private string? _shownItem;
    private string? _mapName;
    private int? _mapId;

    public InGameNotes(HoverMarket? market = null)
    {
        _market = market ?? new HoverMarket();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _feed.Updated += () => _timer.Dispatcher.Invoke(RefreshMarketCard);
        _panel.CloseRequested += () => SetOpen(false);
        _roster.CloseRequested += () => SetRosterOpen(false);
        _panel.SizeChanged += (_, _) =>
        {
            if (_placing || _share == null || !_sharing || !_ui.Open) return;
            Place(_share);
        };
        _timer.Tick += (_, _) => RefreshHover();
    }

    public bool IsOpen => _ui.Open;

    /// <summary>A section is selected, so the card stays on after the menu closes.</summary>
    public bool IsActive => _ui.AnyEnabled;

    public bool IsRosterOpen => _rosterOpen;

    public event Action? OpenChanged;

    public event Action? ActivityChanged;

    public void Attach(Window owner)
    {
        owner.SourceInitialized += (_, _) =>
        {
            _ownerHwnd = new WindowInteropHelper(owner).Handle;
            _hook = HwndSource.FromHwnd(_ownerHwnd);
            _hook?.AddHook(WndProc);
            RegisterHotKey(_ownerHwnd, HotkeyId, ModControl | ModShift, VkM);
            RegisterHotKey(_ownerHwnd, RosterHotkeyId, ModControl | ModShift, VkX);
        };
    }

    public void SetOpen(bool open)
    {
        var changed = _ui.Open != open;
        _ui.SetOpen(open);
        Apply();
        if (changed) OpenChanged?.Invoke();
    }

    public void Toggle() => SetOpen(!_ui.Open);

    public void SetSharing(bool sharing)
    {
        _sharing = sharing;
        if (!sharing)
        {
            ForgetTooltip();
            SetRosterOpen(false);
        }

        Apply();
    }

    public void NoteMap(string? mapName)
    {
        var next = string.IsNullOrWhiteSpace(mapName) ? null : mapName.Trim();
        var nextId = MapCatalog.Match(next)?.Id;
        var changed = !string.Equals(_mapName, next, StringComparison.Ordinal)
            || _mapId != nextId;
        _mapName = next;
        _mapId = nextId;
        if (changed && _rosterOpen) RefreshRoster();
    }

    public void ToggleRoster() => SetRosterOpen(!_rosterOpen);

    public void SetRosterOpen(bool open)
    {
        if (_rosterOpen == open)
        {
            if (open) RefreshRoster();
            return;
        }

        _rosterOpen = open;
        if (!open)
        {
            if (_roster.IsVisible) _roster.Hide();
            return;
        }

        RefreshRoster();
        PlaceRoster();
    }

    public void Place(ShareSource source)
    {
        _share = source;
        if (!GameInFront())
        {
            HideCard();
            if (_panel.IsVisible) _panel.Hide();
            if (_roster.IsVisible) _roster.Hide();
            return;
        }

        if (_rosterOpen) PlaceRoster();
        if (!_sharing || !_ui.Open || _placing) return;
        if (!GameClientBounds.TryGet(source, out var client))
        {
            if (_panel.IsVisible) _panel.Hide();
            return;
        }

        _placing = true;
        try
        {
            ShowPanel();
            var (scaleX, scaleY) = OverlayChrome.Scale(_panel);
            var place = NotesLayout.Panel(
                client.Width,
                client.Height,
                (int)Math.Ceiling(_panel.Width * scaleX),
                (int)Math.Ceiling(_panel.BodyHeight * scaleY));
            _panel.MoveTo(client.X + place.X, client.Y + place.Y);
        }
        finally
        {
            _placing = false;
        }
    }

    public void NoteFrame(CapturedFrame frame)
    {
        // The scanners use this grab. The item card copies the pointer area on its own timer.
        _ = frame;
    }

    public void RememberShop(FmFrameInput shop, IReadOnlyList<SoldListing> sold, bool sample)
    {
        var place = HoverMarket.PlaceOf(shop.ShopName ?? "", shop.MapName ?? "");
        var owner = shop.Owner ?? "";
        var at = DateTimeOffset.UtcNow;
        foreach (var row in shop.Rows)
        {
            _market.ObserveShop(row.Item, owner, place, row.PriceEach, row.Quantity, at, sample);
        }

        foreach (var sale in sold)
        {
            _market.ObserveSale(sale.Item, sale.PriceEach, at, sample);
        }

        _market.Save();
    }

    public void CloseOwner(string owner)
    {
        _market.CloseOwner(owner);
        _market.Save();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        if (_ownerHwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_ownerHwnd, HotkeyId);
            UnregisterHotKey(_ownerHwnd, RosterHotkeyId);
        }

        _hook?.RemoveHook(WndProc);
        _panel.Close();
        _card.Close();
        _roster.Close();
    }

    private void RefreshRoster()
    {
        IReadOnlyList<MobInfo> mobs = _mapId is int id ? MobCatalog.OnMap(id) : [];
        _roster.ShowRoster(_mapName, _mapId, mobs);
    }

    private void PlaceRoster()
    {
        if (!_rosterOpen || _share == null || !GameInFront()) return;
        if (!GameClientBounds.TryGet(_share, out var client)) return;
        var (scaleX, scaleY) = OverlayChrome.Scale(_roster);
        var width = (int)Math.Ceiling(_roster.Width * scaleX);
        var height = (int)Math.Ceiling(_roster.Height * scaleY);
        var x = Math.Max(8, client.Width - width - 16);
        var y = Math.Max(8, Math.Min(72, client.Height - height - 8));
        _roster.MoveTo(client.X + x, client.Y + y);
    }

    private void Apply()
    {
        if (_sharing && _ui.AnyEnabled)
        {
            if (!_timer.IsEnabled) _timer.Start();
        }
        else
        {
            _timer.Stop();
            HideCard();
        }

        if (_sharing && _ui.Open)
        {
            if (_share != null) Place(_share);
            else if (GameInFront()) ShowPanel();
            return;
        }

        if (_panel.IsVisible) _panel.Hide();
    }

    private void ShowPanel()
    {
        if (!_bound)
        {
            _panel.Bind(_ui, () =>
            {
                ActivityChanged?.Invoke();
                Apply();
                RefreshHover();
            });
            _bound = true;
        }

        if (!_panel.IsVisible) _panel.Show();
    }

    private void RefreshHover()
    {
        if (!_sharing || !_ui.AnyEnabled || _share == null || !GameInFront())
        {
            HideCard();
            if (_share != null && !GameInFront() && _panel.IsVisible) _panel.Hide();
            return;
        }

        if (_ui.Open && !_panel.IsVisible) Place(_share);

        if (!GameClientBounds.TryGet(_share, out var client)
            || !GameClientBounds.TryCursor(_share, client, out var cursorX, out var cursorY))
        {
            HideCard();
            return;
        }

        if (CursorOnCard()) return;

        if (_titleAt is { } held
            && Math.Abs(cursorX - _hitCursorX) + Math.Abs(cursorY - _hitCursorY) <= 24
            && _titleHash is int heldHash)
        {
            var title = HoverSample.Copy(_share, client, held.X, held.Y, held.Width, held.Height);
            if (title != null)
            {
                var again = TooltipTitle.Hash(title.Value.Frame.Bgra, title.Value.Frame.Width, title.Value.Frame.Height, title.Value.Frame.Width * 4, new PixelRect(0, 0, title.Value.Frame.Width, title.Value.Frame.Height));
                if (again == heldHash && _names.HasCandidate)
                {
                    _misses = 0;
                    ShowSettled(_names.Ready(again, ++_sampleId, () => null));
                    return;
                }
            }
        }

        // Tall inventory tips put the pale icon well above the cursor — the
        // sample and Find window must cover SearchUp or Crow/Wand miss entirely.
        var sampleX = cursorX - ItemTooltipFinder.SearchSide;
        var sampleY = cursorY - ItemTooltipFinder.SearchUp;
        var sampleW = ItemTooltipFinder.SearchSide * 2;
        var sampleH = ItemTooltipFinder.SearchUp + ItemTooltipFinder.SearchDown;
        var shot = HoverSample.Copy(_share, client, sampleX, sampleY, sampleW, sampleH);
        if (shot == null)
        {
            Miss();
            return;
        }

        var frame = shot.Value.Frame;
        var stride = frame.Width * 4;
        var found = ItemTooltipFinder.Find(frame.Bgra, frame.Width, frame.Height, stride, cursorX - shot.Value.OriginX, cursorY - shot.Value.OriginY);
        if (found == null)
        {
            Miss();
            return;
        }

        _misses = 0;
        _hitCursorX = cursorX;
        _hitCursorY = cursorY;
        _anchor = Shift(found.Value.Bounds, shot.Value.OriginX, shot.Value.OriginY);
        _titleAt = Shift(found.Value.Title, shot.Value.OriginX, shot.Value.OriginY);
        _inkScale = found.Value.Icon.Width < 96 ? 2 : 1;
        var hash = TooltipTitle.Hash(frame.Bgra, frame.Width, frame.Height, stride, found.Value.Title);
        _titleHash = hash;
        var titleRect = found.Value.Title;
        var tipBounds = found.Value.Bounds;
        var scale = _inkScale;
        ShowSettled(_names.Ready(hash, ++_sampleId, () => ReadTooltipName(frame.Bgra, frame.Width, frame.Height, stride, titleRect, tipBounds, scale)));
    }

    /// <summary>
    /// Title-band OCR first; if that is empty (tight band / tall tip layout),
    /// fall back to the top strip of the tip so Golden Crow / Maple Shine Wand
    /// still settle a catalog name.
    /// </summary>
    private static string? ReadTooltipName(
        byte[] bgra,
        int width,
        int height,
        int stride,
        PixelRect title,
        PixelRect tip,
        int scale)
    {
        if (!WindowsOcr.IsAvailable) return null;
        var ink = TooltipTitle.Ink(bgra, width, height, stride, title, scale);
        var name = TooltipName.FromLines(WindowsOcr.ReadLines(ink.Bgra, ink.Width, ink.Height));
        if (!string.IsNullOrWhiteSpace(name)) return name;

        var bandHeight = Math.Clamp(Math.Max(title.Height + 28, tip.Height / 4), 32, Math.Max(32, tip.Height));
        var band = new PixelRect(
            tip.X + 2,
            tip.Y + 2,
            Math.Max(8, tip.Width - 4),
            Math.Min(bandHeight, Math.Max(8, tip.Height - 4)));
        var wide = TooltipTitle.Ink(bgra, width, height, stride, band, Math.Min(scale, 2));
        return TooltipName.FromLines(WindowsOcr.ReadLines(wide.Bgra, wide.Width, wide.Height));
    }

    private void Miss()
    {
        if (++_misses <= 1) return;
        ForgetTooltip();
        Conceal();
        _panel.SetStatus("No item tooltip by the pointer.");
    }

    private void ShowSettled(string? name)
    {
        var seen = _names.Latest;
        if (!string.IsNullOrWhiteSpace(seen)) _feed.Quote(seen);
        if (string.IsNullOrWhiteSpace(name))
        {
            _title = null;
            Conceal();
            _panel.SetStatus(WindowsOcr.IsAvailable ? "Reading the name…" : WindowsOcr.Status);
            return;
        }

        _title = name;
        _panel.SetStatus(_title);
        Present(_title);
    }

    private static PixelRect Shift(PixelRect rect, int originX, int originY) =>
        new(rect.X + originX, rect.Y + originY, rect.Width, rect.Height);

    private bool GameInFront()
    {
        if (_share == null) return false;
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        if (IsOverlay(foreground)) return true;

        if (_share.Kind == ShareKind.Window)
        {
            var game = _share.WindowHandle;
            if (!NativeMethods.IsWindow(game) || NativeMethods.IsIconic(game)) return false;
            return NativeMethods.GetAncestor(foreground, 2) == NativeMethods.GetAncestor(game, 2);
        }

        NativeMethods.GetWindowThreadProcessId(foreground, out var pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if (!NativeMethods.GetWindowRect(foreground, out var rect)) return false;
        var cx = rect.Left + (rect.Right - rect.Left) / 2;
        var cy = rect.Top + (rect.Bottom - rect.Top) / 2;
        return cx >= _share.X && cy >= _share.Y && cx < _share.X + _share.Width && cy < _share.Y + _share.Height;
    }

    private bool IsOverlay(IntPtr hwnd)
    {
        var panel = new WindowInteropHelper(_panel).Handle;
        var card = new WindowInteropHelper(_card).Handle;
        var roster = new WindowInteropHelper(_roster).Handle;
        return hwnd != IntPtr.Zero && (hwnd == panel || hwnd == card || hwnd == roster);
    }

    private void ForgetTooltip()
    {
        _anchor = null;
        _titleAt = null;
        _titleHash = null;
        _misses = 0;
        _names.Reset();
        _title = null;
        _shownItem = null;
    }

    private void Present(string name)
    {
        if (_anchor is not { } anchor || _share == null) return;
        if (!GameClientBounds.TryGet(_share, out var client)) return;
        if (!_card.IsVisible || !string.Equals(_shownItem, name, StringComparison.Ordinal)) BindCard(name);
        if (!_card.IsVisible && _shownItem == null) return;

        var (scaleX, scaleY) = OverlayChrome.Scale(_card);
        var place = NotesLayout.BesideTooltip(
            anchor.X,
            anchor.Y,
            anchor.Width,
            anchor.Height,
            client.Width,
            client.Height,
            (int)Math.Ceiling(_card.Width * scaleX),
            (int)Math.Ceiling(_card.BodyHeight * scaleY));
        _card.MoveTo(client.X + place.X, client.Y + place.Y);
    }

    private void RefreshMarketCard()
    {
        if (_disposed || !_ui.AnyEnabled || !_sharing || !GameInFront() || _title == null || _anchor == null || _share == null) return;
        _shownItem = null;
        Present(_title);
    }

    private void BindCard(string name)
    {
        IReadOnlyList<GearRoll> ranges;
        try
        {
            ranges = GearRolls.For(name);
        }
        catch
        {
            ranges = [];
        }

        // Open immediately with catalog ranges. Rolled OCR runs after so a
        // tall equip tip cannot block or abort the card (Golden Crow, etc.).
        if (!ShowHoverCard(name, ranges))
        {
            _shownItem = null;
            Conceal();
            return;
        }

        if (ranges.Count == 0 || !WindowsOcr.IsAvailable) return;
        var expected = name;
        _timer.Dispatcher.BeginInvoke(
            () => EnrichRolledStats(expected, ranges),
            DispatcherPriority.Background);
    }

    private bool ShowHoverCard(string name, IReadOnlyList<GearRoll> rolls)
    {
        try
        {
            var quote = _feed.Quote(name);
            IReadOnlyList<HoverPricePoint> trend;
            IReadOnlyList<HoverShop> shops;
            try
            {
                trend = _market.Trend(name);
                shops = _market.ActiveShops(name);
            }
            catch
            {
                trend = [];
                shops = [];
            }

            var read = new HoverRead
            {
                ItemName = name,
                Quote = PriceCatalog.Lookup(name),
                Trend = trend,
                ListingPrices = quote.Listings,
                SalePrices = quote.Sales,
                MarketStatus = quote.Status,
                Shops = shops,
                Rolls = rolls,
            };
            var view = HoverSections.Compose(read, _ui.IsEnabled, _ui.IsExpanded);
            if (view == null) return false;

            _shownItem = name;
            _card.Show(view, id =>
            {
                _ui.ToggleExpanded(id);
                _shownItem = null;
                if (_title != null) Present(_title);
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EnrichRolledStats(string name, IReadOnlyList<GearRoll> ranges)
    {
        if (_disposed
            || !string.Equals(_title, name, StringComparison.Ordinal)
            || !string.Equals(_shownItem, name, StringComparison.Ordinal)
            || _share == null
            || _anchor == null)
        {
            return;
        }

        IReadOnlyDictionary<string, int> rolled;
        try
        {
            rolled = ReadRolledStats();
        }
        catch
        {
            return;
        }

        // Empty OCR must leave the catalog ranges / track bars alone.
        if (rolled.Count == 0) return;
        if (!string.Equals(_title, name, StringComparison.Ordinal)
            || !string.Equals(_shownItem, name, StringComparison.Ordinal))
        {
            return;
        }

        var withRoll = TooltipStats.Apply(ranges, rolled);
        // Refresh needles in place; never Conceal if this rebuild fails.
        if (!ShowHoverCard(name, withRoll)) return;
    }

    /// <summary>
    /// Read the rolled numbers off the client's tooltip body. Empty when OCR
    /// is off or the pixels cannot be copied. Always inks at 1× so tall equips
    /// stay OCR-able without huge allocations. Catalog STATS still show without
    /// these numbers; the orange needle appears only after a real roll is read.
    /// </summary>
    private IReadOnlyDictionary<string, int> ReadRolledStats()
    {
        try
        {
            if (_share == null || _anchor is not { } anchor || !WindowsOcr.IsAvailable) return EmptyRolled;
            if (anchor.Width < 8 || anchor.Height < 8) return EmptyRolled;
            if (!GameClientBounds.TryGet(_share, out var client)) return EmptyRolled;
            var shot = HoverSample.Copy(_share, client, anchor.X, anchor.Y, anchor.Width, anchor.Height);
            if (shot == null) return EmptyRolled;
            var frame = shot.Value.Frame;
            // Title OCR may use 2× for small icons; rolled digits are large enough at 1×.
            const int scale = 1;
            var ink = TooltipTitle.Ink(
                frame.Bgra,
                frame.Width,
                frame.Height,
                frame.Width * 4,
                new PixelRect(0, 0, frame.Width, frame.Height),
                scale);
            return TooltipStats.FromLines(WindowsOcr.ReadLines(ink.Bgra, ink.Width, ink.Height));
        }
        catch
        {
            return EmptyRolled;
        }
    }

    private static readonly IReadOnlyDictionary<string, int> EmptyRolled =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    private bool CursorOnCard()
    {
        if (!_card.IsVisible || _card.ActualWidth < 1 || _card.ActualHeight < 1) return false;
        if (!NativeMethods.GetCursorPos(out var point)) return false;
        var (scaleX, scaleY) = OverlayChrome.Scale(_card);
        var left = _card.Left * scaleX;
        var top = _card.Top * scaleY;
        var right = left + _card.ActualWidth * scaleX;
        var bottom = top + _card.ActualHeight * scaleY;
        return point.X >= left && point.X < right && point.Y >= top && point.Y < bottom;
    }

    private void HideCard() => Conceal();

    private void Conceal()
    {
        if (_card.IsVisible) _card.Hide();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (id == HotkeyId)
            {
                Toggle();
                handled = true;
            }
            else if (id == RosterHotkeyId)
            {
                ToggleRoster();
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
