using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MarketNotes.Companion.Capture;
using MarketNotes.Companion.Scanning;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// The notes panel and the hover card. Both are separate windows on the
/// client, so a click on the game does not land on them. The card is a stack
/// of sections beside the client's own tooltip or the monster nameplate.
/// </summary>
public sealed class InGameNotes : IDisposable
{
    private const int HotkeyId = 0x4D4E;
    private const int PinHotkeyId = 0x4D58;
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint VkM = 0x4D;
    private const uint VkX = 0x58;
    private const int VkEscape = 0x1B;

    private readonly InGameUi _ui = new();
    private readonly HoverMarket _market;
    private readonly MarketFeed _feed = new();
    private readonly NotesPanelWindow _panel = new();
    private readonly HoverCardWindow _card = new();
    private readonly DispatcherTimer _timer;
    private HwndSource? _hook;
    private IntPtr _ownerHwnd;
    private ShareSource? _share;
    private bool _sharing;
    private bool _bound;
    private bool _placing;
    private bool _disposed;
    private bool _pinned;
    private bool _monsterMode;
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
    private IReadOnlyList<MobCandidate> _mobCandidates = [];
    private int _mobIndex;
    private MobHoverTiming? _mobTiming;

    public InGameNotes(HoverMarket? market = null)
    {
        _market = market ?? new HoverMarket();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _feed.Updated += () => _timer.Dispatcher.Invoke(RefreshMarketCard);
        _panel.CloseRequested += () => SetOpen(false);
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

    public bool IsPinned => _pinned;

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
            RegisterHotKey(_ownerHwnd, PinHotkeyId, ModControl | ModShift, VkX);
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
            _pinned = false;
            ForgetTooltip();
        }

        Apply();
    }

    public void NoteMap(string? mapName)
    {
        _mapName = string.IsNullOrWhiteSpace(mapName) ? null : mapName.Trim();
        _mapId = MapCatalog.Match(_mapName)?.Id;
    }

    public void Place(ShareSource source)
    {
        _share = source;
        if (!GameInFront())
        {
            if (!_pinned) HideCard();
            if (_panel.IsVisible) _panel.Hide();
            return;
        }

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
            UnregisterHotKey(_ownerHwnd, PinHotkeyId);
        }

        _hook?.RemoveHook(WndProc);
        _panel.Close();
        _card.Close();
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
            _pinned = false;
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
            if (!_pinned || !_sharing || !GameInFront())
            {
                _pinned = false;
                HideCard();
            }

            if (_share != null && !GameInFront() && _panel.IsVisible) _panel.Hide();
            return;
        }

        if (_ui.Open && !_panel.IsVisible) Place(_share);

        if (_pinned && EscapeDown())
        {
            _pinned = false;
            if (_title != null) Present(_title);
            else Conceal();
            return;
        }

        if (!GameClientBounds.TryGet(_share, out var client)
            || !GameClientBounds.TryCursor(_share, client, out var cursorX, out var cursorY))
        {
            if (HoverPin.ShouldHideOnMiss(_pinned)) HideCard();
            return;
        }

        if (CursorOnCard()) return;

        // Item tooltips: pixel-hash hold. Monster path settles on catalog name
        // (sprites thrash pixel hashes), so skip this fast path in monster mode.
        if (!_monsterMode
            && _titleAt is { } held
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

        if (_monsterMode
            && _titleHash is int mobHash
            && _names.HasCandidate
            && Math.Abs(cursorX - _hitCursorX) + Math.Abs(cursorY - _hitCursorY) <= 48)
        {
            _misses = 0;
            if (_mobTiming != null) _mobTiming.FromHold = true;
            ShowSettledMob(_names.Ready(mobHash, ++_sampleId, () => null));
            return;
        }

        var shot = HoverSample.Copy(_share, client, cursorX - 620, cursorY - 700, 1240, 1220);
        if (shot == null)
        {
            Miss();
            return;
        }

        var frame = shot.Value.Frame;
        var stride = frame.Width * 4;
        // Item tips win only when an item Notes section is on. Monster-only
        // mode must not bind a pale-square false positive into an empty card.
        var found = _ui.ItemNotesEnabled
            ? ItemTooltipFinder.Find(frame.Bgra, frame.Width, frame.Height, stride, cursorX - shot.Value.OriginX, cursorY - shot.Value.OriginY)
            : null;
        if (found != null)
        {
            ReadItemTooltip(found.Value, shot.Value, frame, stride, cursorX, cursorY);
            return;
        }

        if (_ui.MonsterNotesEnabled)
        {
            ReadMobNameplate(client, cursorX, cursorY);
            return;
        }

        Miss();
    }

    private void ReadItemTooltip(
        ItemTooltipFinder.Hit found,
        HoverSample.Shot shot,
        CapturedFrame frame,
        int stride,
        int cursorX,
        int cursorY)
    {
        _monsterMode = false;
        _mobCandidates = [];
        _mobIndex = 0;
        _misses = 0;
        _hitCursorX = cursorX;
        _hitCursorY = cursorY;
        _anchor = Shift(found.Bounds, shot.OriginX, shot.OriginY);
        _titleAt = Shift(found.Title, shot.OriginX, shot.OriginY);
        _inkScale = found.Icon.Width < 96 ? 2 : 1;
        var hash = TooltipTitle.Hash(frame.Bgra, frame.Width, frame.Height, stride, found.Title);
        _titleHash = hash;
        var titleRect = found.Title;
        var scale = _inkScale;
        ShowSettled(_names.Ready(hash, ++_sampleId, () =>
        {
            if (!WindowsOcr.IsAvailable) return null;
            var ink = TooltipTitle.Ink(frame.Bgra, frame.Width, frame.Height, stride, titleRect, scale);
            return TooltipName.FromLines(WindowsOcr.ReadLines(ink.Bgra, ink.Width, ink.Height));
        }));
    }

    private void ReadMobNameplate(ClientPixels client, int cursorX, int cursorY)
    {
        const int bandWidth = 320;
        const int bandHeight = 96;
        var left = cursorX - bandWidth / 2;
        var top = cursorY - bandHeight + 12;
        var timing = new MobHoverTiming();
        var recognize = Stopwatch.StartNew();
        var stage = Stopwatch.StartNew();
        var shot = HoverSample.Copy(_share!, client, left, top, bandWidth, bandHeight);
        timing.CropMs = stage.ElapsedMilliseconds;
        if (shot == null)
        {
            timing.RecognizeMs = recognize.ElapsedMilliseconds;
            _mobTiming = timing;
            MobHoverLog.Append(timing);
            Miss();
            return;
        }

        var frame = shot.Value.Frame;
        var stride = frame.Width * 4;
        var band = new PixelRect(0, 0, frame.Width, frame.Height);
        _monsterMode = true;
        _hitCursorX = cursorX;
        _hitCursorY = cursorY;
        _anchor = new PixelRect(cursorX - 24, cursorY - 24, 48, 48);
        // Hold the nameplate crop for the near-cursor fast path, but settle on
        // the catalog name — pixel hashes thrash on animated sprites.
        _titleAt = new PixelRect(shot.Value.OriginX, shot.Value.OriginY, frame.Width, frame.Height);
        _inkScale = 2;

        if (!WindowsOcr.IsAvailable)
        {
            _titleHash = null;
            timing.RecognizeMs = recognize.ElapsedMilliseconds;
            _mobTiming = timing;
            MobHoverLog.Append(timing);
            ShowSettledMob(null);
            return;
        }

        stage.Restart();
        var ink = TooltipTitle.Ink(frame.Bgra, frame.Width, frame.Height, stride, band, 2);
        timing.InkMs = stage.ElapsedMilliseconds;
        stage.Restart();
        var lines = WindowsOcr.ReadLines(ink.Bgra, ink.Width, ink.Height);
        timing.OcrMs = stage.ElapsedMilliseconds;
        stage.Restart();
        var ranked = MobCatalog.RankLines(lines, _mapId);
        timing.RankMs = stage.ElapsedMilliseconds;
        timing.RecognizeMs = recognize.ElapsedMilliseconds;
        timing.Candidates = ranked.Count;
        timing.RawOcr = MobNameplate.FromLines(lines);
        _mobTiming = timing;

        if (ranked.Count == 0)
        {
            _titleHash = null;
            _mobCandidates = [];
            MobHoverLog.Append(timing);
            if (_pinned) return;
            _title = null;
            Conceal();
            if (!string.IsNullOrWhiteSpace(timing.RawOcr))
            {
                _misses = 0;
                _panel.SetStatus(timing.StatusLine());
                return;
            }

            // Empty OCR: allow Miss() so status is not stuck on "Reading…".
            Miss();
            return;
        }

        _mobCandidates = ranked;
        _mobIndex = 0;
        var catalogName = ranked[0].Mob.Name;
        timing.Name = catalogName;
        // Stable key = catalog name, so NameHold accepts on the next tick even
        // when the sprite under the crop keeps changing.
        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(catalogName);
        _titleHash = hash;
        _misses = 0;
        ShowSettledMob(_names.Ready(hash, ++_sampleId, () => catalogName));
    }

    private void Miss()
    {
        if (++_misses <= 1) return;
        if (!HoverPin.ShouldHideOnMiss(_pinned))
        {
            if (_title != null) _panel.SetStatus($"{_title} · pinned");
            return;
        }

        ForgetTooltip();
        Conceal();
        _panel.SetStatus(_ui.MonsterNotesEnabled
            ? "No item tooltip or monster name by the pointer."
            : "No item tooltip by the pointer.");
    }

    private void ShowSettled(string? name)
    {
        var seen = _names.Latest;
        if (!string.IsNullOrWhiteSpace(seen)) _feed.Quote(seen);
        if (string.IsNullOrWhiteSpace(name))
        {
            if (_pinned) return;
            _title = null;
            Conceal();
            _panel.SetStatus(WindowsOcr.IsAvailable ? "Reading the name…" : WindowsOcr.Status);
            return;
        }

        if (!HoverPin.ShouldReplace(_pinned, _title, name) && _pinned)
        {
            Present(_title!);
            return;
        }

        _title = name;
        _panel.SetStatus(_title);
        Present(_title);
    }

    private void ShowSettledMob(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || _mobCandidates.Count == 0)
        {
            if (_pinned) return;
            _title = null;
            Conceal();
            if (!WindowsOcr.IsAvailable)
            {
                _panel.SetStatus(WindowsOcr.Status);
                return;
            }

            _panel.SetStatus(_mobTiming?.StatusLine() ?? "Reading the monster…");
            if (_mobTiming is { Candidates: > 0 }) MobHoverLog.Append(_mobTiming);
            return;
        }

        if (!HoverPin.ShouldReplace(_pinned, _title, name) && _pinned)
        {
            Present(_title!);
            return;
        }

        _title = name;
        if (_mobTiming != null) _mobTiming.Name = name;
        Present(_title);
        if (_mobTiming != null)
        {
            _mobTiming.CardShown = _card.IsVisible;
            MobHoverLog.Append(_mobTiming);
            _panel.SetStatus(_mobTiming.StatusLine(name));
            return;
        }

        _panel.SetStatus(name);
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
        return hwnd != IntPtr.Zero && (hwnd == panel || hwnd == card);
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
        _monsterMode = false;
        _mobCandidates = [];
        _mobIndex = 0;
        _mobTiming = null;
    }

    private void Present(string name)
    {
        if (_anchor is not { } anchor || _share == null) return;
        if (!GameClientBounds.TryGet(_share, out var client)) return;
        var key = CardKey(name);
        if (!_card.IsVisible || !string.Equals(_shownItem, key, StringComparison.Ordinal)) BindCard(name);
        if (!_card.IsVisible && _shownItem == null) return;

        var placeWatch = _monsterMode ? Stopwatch.StartNew() : null;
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
        if (placeWatch != null && _mobTiming != null)
        {
            // Placement after the card content is built.
            _mobTiming.ShowMs += placeWatch.ElapsedMilliseconds;
            _mobTiming.BindMs += placeWatch.ElapsedMilliseconds;
        }
    }

    private string CardKey(string name) =>
        _monsterMode
            ? $"mob:{name}:{_mobIndex}:{_pinned}"
            : $"item:{name}:{_pinned}";

    private void RefreshMarketCard()
    {
        if (_disposed || !_ui.AnyEnabled || !_sharing || !GameInFront() || _title == null || _anchor == null || _share == null) return;
        if (_monsterMode) return;
        _shownItem = null;
        Present(_title);
    }

    private void BindCard(string name)
    {
        HoverRead read;
        var timing = _monsterMode ? (_mobTiming ?? new MobHoverTiming { Name = name }) : null;
        var bind = timing != null ? Stopwatch.StartNew() : null;
        if (_monsterMode && _mobCandidates.Count > 0)
        {
            _mobIndex = Math.Clamp(_mobIndex, 0, _mobCandidates.Count - 1);
            var mob = _mobCandidates[_mobIndex].Mob;
            var stage = Stopwatch.StartNew();
            var drops = MobDrops.For(mob);
            timing!.DropsMs = stage.ElapsedMilliseconds;
            read = new HoverRead
            {
                ItemName = mob.Name,
                MobCandidates = _mobCandidates,
                SelectedMobIndex = _mobIndex,
                Mob = mob,
                Drops = drops,
                Pinned = _pinned,
            };
            timing.Name = mob.Name;
            timing.Candidates = _mobCandidates.Count;
        }
        else
        {
            var quote = _feed.Quote(name);
            var ranges = GearRolls.For(name);
            read = new HoverRead
            {
                ItemName = name,
                Quote = PriceCatalog.Lookup(name),
                Trend = _market.Trend(name),
                ListingPrices = quote.Listings,
                SalePrices = quote.Sales,
                MarketStatus = quote.Status,
                Shops = _market.ActiveShops(name),
                Rolls = ranges.Count == 0 ? ranges : TooltipStats.Apply(ranges, ReadRolledStats()),
                Pinned = _pinned,
            };
        }

        var compose = timing != null ? Stopwatch.StartNew() : null;
        var view = HoverSections.Compose(read, _ui.IsEnabled, _ui.IsExpanded);
        if (timing != null && compose != null) timing.ComposeMs = compose.ElapsedMilliseconds;
        if (view == null)
        {
            _shownItem = null;
            Conceal();
            if (timing != null)
            {
                timing.BindMs = bind!.ElapsedMilliseconds;
                _mobTiming = timing;
                MobHoverLog.Append(timing);
            }

            return;
        }

        _shownItem = CardKey(name);
        var show = timing != null ? Stopwatch.StartNew() : null;
        _card.Show(
            view,
            id =>
            {
                _ui.ToggleExpanded(id);
                _shownItem = null;
                if (_title != null) Present(_title);
            },
            SelectMobMatch);
        if (timing != null && show != null && bind != null)
        {
            timing.ShowMs = show.ElapsedMilliseconds;
            timing.BindMs = bind.ElapsedMilliseconds;
            _mobTiming = timing;
        }
    }

    private void SelectMobMatch(int index)
    {
        if (!_monsterMode || _mobCandidates.Count == 0) return;
        _mobIndex = Math.Clamp(index, 0, _mobCandidates.Count - 1);
        _title = _mobCandidates[_mobIndex].Mob.Name;
        _panel.SetStatus(_title);
        _shownItem = null;
        Present(_title);
    }

    private void TogglePin()
    {
        if (!_card.IsVisible && !_pinned) return;
        _pinned = !_pinned;
        if (_title != null)
        {
            _shownItem = null;
            Present(_title);
            _panel.SetStatus(_pinned ? $"{_title} · pinned" : _title);
            return;
        }

        if (!_pinned) Conceal();
    }

    /// <summary>
    /// Read the rolled numbers off the client's tooltip body. Empty when OCR
    /// is off or the tooltip pixels cannot be copied.
    /// </summary>
    private IReadOnlyDictionary<string, int> ReadRolledStats()
    {
        if (_share == null || _anchor is not { } anchor || !WindowsOcr.IsAvailable) return EmptyRolled;
        if (!GameClientBounds.TryGet(_share, out var client)) return EmptyRolled;
        var shot = HoverSample.Copy(_share, client, anchor.X, anchor.Y, anchor.Width, anchor.Height);
        if (shot == null) return EmptyRolled;
        var frame = shot.Value.Frame;
        var ink = TooltipTitle.Ink(
            frame.Bgra,
            frame.Width,
            frame.Height,
            frame.Width * 4,
            new PixelRect(0, 0, frame.Width, frame.Height),
            _inkScale);
        return TooltipStats.FromLines(WindowsOcr.ReadLines(ink.Bgra, ink.Width, ink.Height));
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

    private static bool EscapeDown() => (GetAsyncKeyState(VkEscape) & 0x8000) != 0;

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
            else if (id == PinHotkeyId)
            {
                TogglePin();
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
