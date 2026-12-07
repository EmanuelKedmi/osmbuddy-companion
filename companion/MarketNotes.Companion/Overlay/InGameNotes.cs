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
    private string? _enrichDetail;
    /// <summary>Settled via ocr-hunt synthetic tip — enrich may need pale-strict refine.</summary>
    private bool _settleFromHunt;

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

        // Keep the card readable under the pointer only while the settled tip
        // pixels are still there — otherwise phantoms stick forever on the card.
        if (CursorOnCard())
        {
            if (_titleAt is { } onCardTitle
                && _titleHash is int onCardHash
                && TipTitleStillMatches(_share, client, onCardTitle, onCardHash))
            {
                return;
            }

            Miss();
            return;
        }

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
            TraceHover(new NotesHoverTrace { Stage = "crop-miss", Note = $"sample {sampleW}x{sampleH}" });
            Miss();
            return;
        }

        var frame = shot.Value.Frame;
        var stride = frame.Width * 4;
        var localX = cursorX - shot.Value.OriginX;
        var localY = cursorY - shot.Value.OriginY;
        var probe = ItemTooltipFinder.Probe(frame.Bgra, frame.Width, frame.Height, stride, localX, localY);
        ItemTooltipFinder.Hit found;
        string? huntRaw = null;
        string? huntName = null;
        var fromHunt = false;
        if (probe.Hit is { } hit)
        {
            found = hit;
            // pale-loose often latches battle HUD; peek title and fall through to hunt.
            if (string.Equals(probe.Method, "pale-loose", StringComparison.Ordinal)
                || string.Equals(probe.Method, "navy-chrome", StringComparison.Ordinal))
            {
                var peek = ReadTooltipName(
                    frame.Bgra, frame.Width, frame.Height, stride, found.Title, found.Bounds,
                    found.Icon.Width < 96 ? 2 : 1, out var peekRaw);
                if (!TooltipName.CanBindItem(peek)
                    || TooltipName.IsBattleChrome(peek)
                    || LinesLookLikeBattle(peekRaw))
                {
                    TraceHover(new NotesHoverTrace
                    {
                        Stage = "reject-hud",
                        Find = probe.Method,
                        Tip = $"{found.Bounds.Width}x{found.Bounds.Height}",
                        OcrRaw = peekRaw,
                        OcrName = peek,
                        Note = "battle chrome / non-item — try ocr-hunt",
                    });
                    if (TryOcrHuntTip(frame.Bgra, frame.Width, frame.Height, stride, localX, localY, out found, out huntRaw, out huntName)
                        && TooltipName.CanBindItem(huntName))
                    {
                        fromHunt = true;
                        probe = new ItemTooltipFinder.ProbeResult(found, "ocr-hunt", probe.PaleRuns, probe.Icons, probe.Boxed, huntName ?? "-");
                        TraceHover(new NotesHoverTrace
                        {
                            Stage = "ocr-hunt",
                            Find = "ocr-hunt",
                            Tip = $"{found.Bounds.Width}x{found.Bounds.Height}",
                            OcrRaw = huntRaw,
                            OcrName = huntName,
                        });
                    }
                    else
                    {
                        Miss();
                        return;
                    }
                }
            }
        }
        else if (TryOcrHuntTip(frame.Bgra, frame.Width, frame.Height, stride, localX, localY, out found, out huntRaw, out huntName)
                 && TooltipName.CanBindItem(huntName))
        {
            fromHunt = true;
            probe = new ItemTooltipFinder.ProbeResult(found, "ocr-hunt", probe.PaleRuns, probe.Icons, probe.Boxed, huntName ?? "-");
            TraceHover(new NotesHoverTrace
            {
                Stage = "ocr-hunt",
                Find = "ocr-hunt",
                Tip = $"{found.Bounds.Width}x{found.Bounds.Height}",
                OcrRaw = huntRaw,
                OcrName = huntName,
            });
        }
        else
        {
            TraceHover(new NotesHoverTrace
            {
                Stage = "find-miss",
                Find = $"{probe.Method} pale={probe.PaleRuns} icons={probe.Icons} boxed={probe.Boxed}",
                Note = probe.Detail,
            });
            Miss();
            return;
        }

        _misses = 0;
        _hitCursorX = cursorX;
        _hitCursorY = cursorY;
        _anchor = Shift(found.Bounds, shot.Value.OriginX, shot.Value.OriginY);
        _titleAt = Shift(found.Title, shot.Value.OriginX, shot.Value.OriginY);
        _settleFromHunt = fromHunt;
        _inkScale = found.Icon.Width < 96 ? 2 : 1;
        var hash = TooltipTitle.Hash(frame.Bgra, frame.Width, frame.Height, stride, found.Title);
        _titleHash = hash;
        var titleRect = found.Title;
        var tipBounds = found.Bounds;
        var scale = _inkScale;
        string? ocrRaw = huntRaw;
        // ocr-hunt already has the catalog name — do not re-OCR a synthetic
        // title strip (live 105c03e: Wand stuck on ocr-pending / Reading…).
        if (fromHunt && !string.IsNullOrWhiteSpace(huntName))
        {
            ShowSettled(_names.Ready(hash, ++_sampleId, () => huntName), probe, found, huntRaw);
            return;
        }

        ShowSettled(_names.Ready(hash, ++_sampleId, () =>
        {
            var read = ReadTooltipName(frame.Bgra, frame.Width, frame.Height, stride, titleRect, tipBounds, scale, out ocrRaw);
            return read;
        }), probe, found, ocrRaw);
    }

    private static bool LinesLookLikeBattle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var hits = 0;
        foreach (var part in raw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (TooltipName.IsBattleChrome(part)) hits++;
        }

        return hits >= 1;
    }

    private static bool TipTitleStillMatches(
        ShareSource share,
        ClientPixels client,
        PixelRect titleAt,
        int expectedHash)
    {
        var title = HoverSample.Copy(share, client, titleAt.X, titleAt.Y, titleAt.Width, titleAt.Height);
        if (title == null) return false;
        var again = TooltipTitle.Hash(
            title.Value.Frame.Bgra,
            title.Value.Frame.Width,
            title.Value.Frame.Height,
            title.Value.Frame.Width * 4,
            new PixelRect(0, 0, title.Value.Frame.Width, title.Value.Frame.Height));
        return again == expectedHash;
    }

    /// <summary>
    /// When pale/navy Find misses, OCR several bands around the cursor for an
    /// equip title and synthesize a tip rect so BindCard can run immediately.
    /// </summary>
    private static bool TryOcrHuntTip(
        byte[] bgra,
        int width,
        int height,
        int stride,
        int cursorX,
        int cursorY,
        out ItemTooltipFinder.Hit found,
        out string? raw,
        out string? name)
    {
        found = default;
        raw = null;
        name = null;
        if (!WindowsOcr.IsAvailable) return false;

        foreach (var band in HuntBands(width, height, cursorX, cursorY))
        {
            if (TryHuntBand(bgra, width, height, stride, band, out found, out raw, out name))
            {
                return true;
            }
        }

        // Narrow title strips near the cursor — Crow when tip sits above bands.
        foreach (var strip in HuntStrips(width, height, cursorX, cursorY))
        {
            if (TryHuntBand(bgra, width, height, stride, strip, out found, out raw, out name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryHuntBand(
        byte[] bgra,
        int width,
        int height,
        int stride,
        PixelRect band,
        out ItemTooltipFinder.Hit found,
        out string? raw,
        out string? name)
    {
        found = default;
        raw = null;
        name = null;
        if (band.Width < 80 || band.Height < 36) return false;
        foreach (var scale in (ReadOnlySpan<int>)[1, 2])
        {
            foreach (var loose in (ReadOnlySpan<bool>)[false, true])
            {
                var ink = loose
                    ? TooltipTitle.InkLoose(bgra, width, height, stride, band, scale)
                    : TooltipTitle.Ink(bgra, width, height, stride, band, scale);
                var lines = WindowsOcr.ReadLines(ink.Bgra, ink.Width, ink.Height);
                var joined = string.Join("|", lines);
                // Live phantom: chat Maple888 / Notes card / quests OCR→Wand without a tip.
                if (TooltipName.LooksLikeNotesCard(joined)) continue;
                if (!TooltipName.LooksLikeItemTooltip(lines)) continue;
                var resolved = TooltipName.FromLines(lines);
                if (string.IsNullOrWhiteSpace(resolved)) continue;
                if (!PriceCatalog.TryExact(resolved, out _) && GearRolls.For(resolved).Count == 0) continue;

                raw = joined;
                name = resolved;
                // Tip-sized box only — never full-sample HuntStrip (1400×460).
                // Tall Maple Shine tips need ~560–640px so STATS rows sit in the crop.
                var tipW = Math.Clamp(Math.Min(Math.Max(band.Width, 280), 380), 80, Math.Min(380, width - band.X));
                var tipH = Math.Clamp(Math.Min(Math.Max(band.Height, 520), 640), 80, Math.Min(720, height - band.Y));
                var tip = new PixelRect(band.X, band.Y, tipW, tipH);
                var title = new PixelRect(
                    tip.X + 4,
                    tip.Y + 4,
                    Math.Max(8, tip.Width - 8),
                    Math.Min(72, Math.Max(32, tip.Height / 5)));
                var icon = new PixelRect(tip.X + 8, tip.Y + Math.Min(40, tip.Height / 5), 48, 48);
                found = new ItemTooltipFinder.Hit(tip, title, icon);
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<PixelRect> HuntBands(int width, int height, int cursorX, int cursorY)
    {
        // Inventory tip may open right, left, or mostly above the slot.
        yield return Band(width, height, cursorX + 8, cursorY - 220, 340, 460);
        yield return Band(width, height, cursorX - 340, cursorY - 220, 340, 460);
        yield return Band(width, height, cursorX - 160, cursorY - 360, 360, 480);
        yield return Band(width, height, cursorX - 40, cursorY - 140, 280, 400);
        yield return Band(width, height, cursorX - 220, cursorY - 80, 440, 360);
        yield return Band(width, height, cursorX - 100, cursorY - 500, 360, 520);
    }

    private static IEnumerable<PixelRect> HuntStrips(int width, int height, int cursorX, int cursorY)
    {
        // Narrow title strips near the cursor — full-width strips OCR'd chat,
        // Notes card, and Cursor UI into Maple Shine Wand phantoms.
        var y0 = Math.Clamp(cursorY - 420, 0, Math.Max(0, height - 1));
        var y1 = Math.Clamp(cursorY + 80, 0, height);
        for (var y = y0; y + 70 < y1; y += 48)
        {
            yield return Band(width, height, cursorX - 200, y, 400, 90);
        }
    }

    private static PixelRect Band(int width, int height, int x, int y, int w, int h)
    {
        var x0 = Math.Clamp(x, 0, Math.Max(0, width - 1));
        var y0 = Math.Clamp(y, 0, Math.Max(0, height - 1));
        var bw = Math.Min(w, width - x0);
        var bh = Math.Min(h, height - y0);
        return new PixelRect(x0, y0, Math.Max(0, bw), Math.Max(0, bh));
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
        int scale,
        out string? raw)
    {
        raw = null;
        if (!WindowsOcr.IsAvailable) return null;
        var ink = TooltipTitle.Ink(bgra, width, height, stride, title, scale);
        var lines = WindowsOcr.ReadLines(ink.Bgra, ink.Width, ink.Height);
        raw = string.Join("|", lines);
        var name = TooltipName.FromLines(lines);
        if (!string.IsNullOrWhiteSpace(name)) return name;

        var bandHeight = Math.Clamp(Math.Max(title.Height + 28, tip.Height / 4), 32, Math.Max(32, tip.Height));
        var band = new PixelRect(
            tip.X + 2,
            tip.Y + 2,
            Math.Max(8, tip.Width - 4),
            Math.Min(bandHeight, Math.Max(8, tip.Height - 4)));
        var wide = TooltipTitle.Ink(bgra, width, height, stride, band, Math.Min(scale, 2));
        var wideLines = WindowsOcr.ReadLines(wide.Bgra, wide.Width, wide.Height);
        raw = string.Join("|", wideLines);
        return TooltipName.FromLines(wideLines);
    }

    private void Miss()
    {
        // Tall tips flicker between find hits — tolerate a couple misses so the
        // card does not vanish while OCR/Find recovers. Keep this short so a
        // phantom ocr-hunt cannot stick after the tip is gone.
        if (++_misses <= 2) return;
        TraceHover(new NotesHoverTrace { Stage = "miss-clear", Note = $"misses={_misses}" });
        ForgetTooltip();
        Conceal();
        _panel.SetStatus("No item tooltip by the pointer.");
    }

    private void ShowSettled(
        string? name,
        ItemTooltipFinder.ProbeResult? probe = null,
        ItemTooltipFinder.Hit? hit = null,
        string? ocrRaw = null)
    {
        var seen = _names.Latest;
        if (!string.IsNullOrWhiteSpace(seen)) _feed.Quote(seen);
        if (string.IsNullOrWhiteSpace(name))
        {
            _title = null;
            Conceal();
            var reading = WindowsOcr.IsAvailable ? "Reading the name…" : WindowsOcr.Status;
            if (probe != null)
            {
                TraceHover(new NotesHoverTrace
                {
                    Stage = "ocr-pending",
                    Find = $"{probe.Value.Method} pale={probe.Value.PaleRuns} icons={probe.Value.Icons} boxed={probe.Value.Boxed}",
                    Tip = hit is { } h ? $"{h.Bounds.X},{h.Bounds.Y} {h.Bounds.Width}x{h.Bounds.Height}" : null,
                    TitleRect = hit is { } t ? $"{t.Title.X},{t.Title.Y} {t.Title.Width}x{t.Title.Height}" : null,
                    OcrRaw = ocrRaw,
                    OcrName = seen,
                    Note = reading,
                });
            }
            else
            {
                _panel.SetStatus(reading);
            }

            return;
        }

        if (!TooltipName.CanBindItem(name)
            || TooltipName.IsBattleChrome(name)
            || LinesLookLikeBattle(ocrRaw)
            || TooltipName.LooksLikeNotesCard(ocrRaw))
        {
            _title = null;
            Conceal();
            TraceHover(new NotesHoverTrace
            {
                Stage = "reject-non-item",
                Find = probe?.Method,
                Tip = hit is { } h ? $"{h.Bounds.X},{h.Bounds.Y} {h.Bounds.Width}x{h.Bounds.Height}" : null,
                OcrRaw = ocrRaw,
                OcrName = name,
                Note = "no catalog/equip bind (skip Pricing-only HUD)",
            });
            return;
        }

        _title = name;
        if (probe != null)
        {
            TraceHover(new NotesHoverTrace
            {
                Stage = "name-settled",
                Find = probe.Value.Method,
                Tip = hit is { } h ? $"{h.Bounds.X},{h.Bounds.Y} {h.Bounds.Width}x{h.Bounds.Height}" : null,
                TitleRect = hit is { } t ? $"{t.Title.X},{t.Title.Y} {t.Title.Width}x{t.Title.Height}" : null,
                OcrRaw = ocrRaw,
                OcrName = name,
            });
        }
        else
        {
            _panel.SetStatus(_title);
        }

        Present(_title);
    }

    private void TraceHover(NotesHoverTrace trace)
    {
        NotesHoverLog.Append(trace);
        var status = trace.StatusLine();
        if (NotesHoverLog.ShouldShowStatus(status)) _panel.SetStatus(status);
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
        _settleFromHunt = false;
        _enrichDetail = null;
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
        if (!TooltipName.CanBindItem(name))
        {
            TraceHover(new NotesHoverTrace
            {
                Stage = "bind-skip",
                OcrName = name,
                Note = "non-catalog / battle chrome",
            });
            Conceal();
            return;
        }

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
        if (!ShowHoverCard(name, ranges, stage: "bind"))
        {
            _shownItem = null;
            Conceal();
            TraceHover(new NotesHoverTrace
            {
                Stage = "compose-null",
                OcrName = name,
                Rolls = $"catalog={ranges.Count}",
                Note = "ShowHoverCard failed",
            });
            return;
        }

        if (ranges.Count == 0 || !WindowsOcr.IsAvailable) return;
        var expected = name;
        // Let the tip finish painting, then OCR rolls (immediate Background was
        // enrich-empty on Crow/Wand while avg marks showed).
        _timer.Dispatcher.BeginInvoke(
            () => EnrichRolledStats(expected, ranges, attempt: 0),
            DispatcherPriority.ApplicationIdle);
    }

    private bool ShowHoverCard(string name, IReadOnlyList<GearRoll> rolls, string stage = "show")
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
            var stats = view.Sections.FirstOrDefault(section => section.Id == "gear-rolls");
            var needles = stats == null
                ? "-"
                : string.Join(",", stats.Stats.Select(row =>
                    row.Rolled is int rolled
                        ? $"{row.Stat}:{rolled}@{row.Needle:0.##}"
                        : $"{row.Stat}:avg@{row.Needle:0.##}"));
            TraceHover(new NotesHoverTrace
            {
                Stage = stage,
                OcrName = name,
                Sections = string.Join("+", view.Sections.Select(section => section.Id)),
                Rolls = $"n={rolls.Count} rolled={rolls.Count(roll => roll.Rolled != null)}",
                Needles = needles,
            });
            return true;
        }
        catch (Exception ex)
        {
            TraceHover(new NotesHoverTrace
            {
                Stage = stage + "-throw",
                OcrName = name,
                Note = ex.GetType().Name,
            });
            return false;
        }
    }

    private void EnrichRolledStats(string name, IReadOnlyList<GearRoll> ranges, int attempt)
    {
        if (_disposed
            || !string.Equals(_title, name, StringComparison.Ordinal)
            || !string.Equals(_shownItem, name, StringComparison.Ordinal)
            || _share == null
            || _anchor == null)
        {
            TraceHover(new NotesHoverTrace
            {
                Stage = "enrich-skip",
                OcrName = name,
                Note = $"title={_title} shown={_shownItem} anchor={_anchor != null} try={attempt}",
            });
            return;
        }

        IReadOnlyDictionary<string, int> rolled;
        try
        {
            // Always OCR the settled tip rect (never pale-loose HUD). Multi-pass
            // merge so tall Wand tips land WATK+MATK+INT+HP+MP, not avg-only.
            rolled = ReadRolledStats(ranges);
            if (rolled.Count < ranges.Count)
            {
                // ocr-hunt synthetic boxes often miss the pale tip body — prefer a
                // real pale-strict/relaxed tip of similar size, then OCR again.
                if (TryRefinePaleStrictForEnrich())
                {
                    var again = ReadRolledStats(ranges);
                    if (again.Count > 0)
                    {
                        var merged = new Dictionary<string, int>(rolled, StringComparer.OrdinalIgnoreCase);
                        TooltipStats.MergeInto(merged, again, ranges);
                        rolled = merged;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            TraceHover(new NotesHoverTrace
            {
                Stage = "enrich-throw",
                OcrName = name,
                Note = ex.GetType().Name,
            });
            return;
        }

        var incomplete = rolled.Count > 0 && rolled.Count < ranges.Count;
        if (rolled.Count == 0 || (incomplete && attempt < 2))
        {
            TraceHover(new NotesHoverTrace
            {
                Stage = rolled.Count == 0 ? "enrich-empty" : "enrich-partial",
                OcrName = name,
                Tip = _anchor is { } a ? $"{a.Width}x{a.Height}" : null,
                Rolls = $"got={rolled.Count}/{ranges.Count}",
                Note = $"try={attempt};{_enrichDetail ?? "keep avg orange needles"}",
            });
            if (attempt < 2)
            {
                var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160 + attempt * 140) };
                delay.Tick += (_, _) =>
                {
                    delay.Stop();
                    EnrichRolledStats(name, ranges, attempt + 1);
                };
                delay.Start();
            }

            // Apply whatever rolls we have; unread rows keep avg orange (main).
            if (rolled.Count == 0) return;
        }

        if (!string.Equals(_title, name, StringComparison.Ordinal)
            || !string.Equals(_shownItem, name, StringComparison.Ordinal))
        {
            return;
        }

        var withRoll = TooltipStats.Apply(ranges, rolled);
        TraceHover(new NotesHoverTrace
        {
            Stage = "enrich-apply",
            OcrName = name,
            Tip = _anchor is { } tip ? $"{tip.Width}x{tip.Height}" : null,
            Rolls = string.Join(",", rolled.Select(pair => $"{pair.Key}={pair.Value}")),
            Needles = string.Join(",", withRoll.Select(roll =>
                roll.Rolled is int value ? $"{roll.Stat}:{value}" : $"{roll.Stat}:avg")),
            Note = _enrichDetail,
        });
        // Refresh needles in place; never Conceal if this rebuild fails.
        _ = ShowHoverCard(name, withRoll, stage: "enrich-show");
    }

    /// <summary>
    /// Prefer a real pale tip over an ocr-hunt synthetic band — but never
    /// pale-loose / navy-chrome (battle HUD 617×761).
    /// </summary>
    private bool TryRefinePaleStrictForEnrich()
    {
        if (_share == null || !GameClientBounds.TryGet(_share, out var client)) return false;
        if (_anchor is not { } settle) return false;
        var sampleX = _hitCursorX - ItemTooltipFinder.SearchSide;
        var sampleY = _hitCursorY - ItemTooltipFinder.SearchUp;
        var sampleW = ItemTooltipFinder.SearchSide * 2;
        var sampleH = ItemTooltipFinder.SearchUp + ItemTooltipFinder.SearchDown;
        var shot = HoverSample.Copy(_share, client, sampleX, sampleY, sampleW, sampleH);
        if (shot == null) return false;
        var frame = shot.Value.Frame;
        var stride = frame.Width * 4;
        var localX = _hitCursorX - shot.Value.OriginX;
        var localY = _hitCursorY - shot.Value.OriginY;
        var probe = ItemTooltipFinder.Probe(frame.Bgra, frame.Width, frame.Height, stride, localX, localY);
        if (probe.Hit is not { } hit) return false;
        if (probe.Method is not ("pale-strict" or "pale-relaxed")) return false;
        var next = Shift(hit.Bounds, shot.Value.OriginX, shot.Value.OriginY);
        if (next.Width > 480 || next.Height > 720) return false;
        var settleArea = Math.Max(1, settle.Width * settle.Height);
        var nextArea = Math.Max(1, next.Width * next.Height);
        // Allow a taller real tip than the synthetic hunt box, but not a HUD.
        if (nextArea > settleArea * 3 && next.Width > 420) return false;
        _anchor = next;
        _titleAt = Shift(hit.Title, shot.Value.OriginX, shot.Value.OriginY);
        _settleFromHunt = false;
        return true;
    }

    /// <summary>
    /// Multi-pass OCR of the settled tip crop only — full tip + bands, ink and
    /// loose, scale 1/2. Merge catalog-matching rolls (live d103eef: single Ink
    /// pass on ocr-hunt tip was always enrich-empty → avg needles).
    /// </summary>
    private IReadOnlyDictionary<string, int> ReadRolledStats(IReadOnlyList<GearRoll> expected)
    {
        _enrichDetail = null;
        try
        {
            if (_share == null || _anchor is not { } anchor || !WindowsOcr.IsAvailable)
            {
                _enrichDetail = "ocr-unavailable";
                return EmptyRolled;
            }

            if (anchor.Width < 8 || anchor.Height < 8)
            {
                _enrichDetail = "anchor-too-small";
                return EmptyRolled;
            }

            if (!GameClientBounds.TryGet(_share, out var client))
            {
                _enrichDetail = "no-client";
                return EmptyRolled;
            }

            // Settled tip rect (+ small pad). Do not inflate into nearby HUD.
            var cropW = Math.Clamp(anchor.Width + 8, 8, 480);
            var cropH = Math.Clamp(anchor.Height + 8, 8, 720);
            var shot = HoverSample.Copy(_share, client, anchor.X, anchor.Y, cropW, cropH);
            if (shot == null)
            {
                shot = HoverSample.Copy(
                    _share,
                    client,
                    anchor.X,
                    anchor.Y,
                    Math.Max(8, anchor.Width),
                    Math.Max(8, anchor.Height));
            }

            if (shot == null)
            {
                _enrichDetail = $"crop-miss {cropW}x{cropH}";
                return EmptyRolled;
            }

            var frame = shot.Value.Frame;
            var stride = frame.Width * 4;
            var merged = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            string? bestRaw = null;
            var passes = 0;
            foreach (var region in TipBodyRegions(frame.Width, frame.Height))
            {
                foreach (var scale in (ReadOnlySpan<int>)[1, 2])
                {
                    foreach (var loose in (ReadOnlySpan<bool>)[false, true])
                    {
                        var ink = loose
                            ? TooltipTitle.InkLoose(frame.Bgra, frame.Width, frame.Height, stride, region, scale)
                            : TooltipTitle.Ink(frame.Bgra, frame.Width, frame.Height, stride, region, scale);
                        var lines = WindowsOcr.ReadLines(ink.Bgra, ink.Width, ink.Height);
                        if (lines.Count > 0) bestRaw = string.Join("|", lines);
                        var rolled = TooltipStats.FromLines(lines);
                        if (rolled.Count == 0) continue;
                        passes++;
                        TooltipStats.MergeInto(merged, rolled, expected);
                    }
                }
            }

            _enrichDetail = merged.Count > 0
                ? $"merged={merged.Count}/{expected.Count} passes={passes} crop={frame.Width}x{frame.Height} hunt={_settleFromHunt} keys={string.Join(",", merged.Keys)}"
                : $"no-stat-lines crop={frame.Width}x{frame.Height} hunt={_settleFromHunt} raw={TrimOcr(bestRaw ?? "", 120)}";
            return merged.Count > 0 ? merged : EmptyRolled;
        }
        catch (Exception ex)
        {
            _enrichDetail = "throw:" + ex.GetType().Name;
            return EmptyRolled;
        }
    }

    /// <summary>
    /// Full tip plus overlapping bands — tall Maple Shine tips put ATT near the
    /// top of the body and MP near the bottom.
    /// </summary>
    private static IEnumerable<PixelRect> TipBodyRegions(int width, int height)
    {
        yield return new PixelRect(0, 0, width, height);
        var band = Math.Max(72, height / 3);
        for (var y = 0; y < height; y += Math.Max(36, band / 2))
        {
            var h = Math.Min(band, height - y);
            if (h < 48) break;
            yield return new PixelRect(0, y, width, h);
        }
    }

    private static string TrimOcr(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";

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
