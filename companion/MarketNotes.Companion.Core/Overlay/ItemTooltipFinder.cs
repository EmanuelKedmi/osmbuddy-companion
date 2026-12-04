using MarketNotes.Companion.Scanning;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// Finds the client's item tooltip by the opaque pale square behind the item
/// icon. Every item tooltip has one, and its color does not depend on what is
/// behind the tooltip. The rest of the tooltip is a translucent navy, so a
/// pixel there is about 19% background over a fixed navy. The square has to
/// sit in that navy on all four sides. Measured at 64 px wide when the game
/// is at 100%; the box edges are offsets from the square in that unit.
/// </summary>
public static class ItemTooltipFinder
{
    public readonly record struct Hit(PixelRect Bounds, PixelRect Title, PixelRect Icon);

    /// <summary>Live diagnosis for notes-hover.log (temporary).</summary>
    public readonly record struct ProbeResult(Hit? Hit, string Method, int PaleRuns, int Icons, int Boxed, string Detail);

    private const double IconUnit = 64;
    private const double LeftFromIcon = 20;
    private const double TopFromIcon = 42;
    private const double MaxWidth = 380;
    // Tall inventory equips (Maple weapons, Crow family, …) need more than the
    // old 640-unit cap or the pale icon sits above the scan window and Find misses.
    private const double MaxHeight = 960;
    /// <summary>How far above the cursor the pale-icon search looks.</summary>
    public const int SearchUp = 1100;
    /// <summary>How far below the cursor the pale-icon search looks.</summary>
    public const int SearchDown = 640;
    /// <summary>Horizontal half-width of the pale-icon search.</summary>
    public const int SearchSide = 700;

    public static Hit? Find(byte[] bgra, int width, int height, int stride, int cursorX, int cursorY) =>
        Probe(bgra, width, height, stride, cursorX, cursorY).Hit;

    public static ProbeResult Probe(byte[] bgra, int width, int height, int stride, int cursorX, int cursorY)
    {
        if (width < 64 || height < 64 || stride < width * 4 || bgra.Length < height * stride)
        {
            return new ProbeResult(null, "reject", 0, 0, 0, "frame-too-small");
        }

        var x0 = Math.Clamp(cursorX - SearchSide, 2, width - 3);
        var x1 = Math.Clamp(cursorX + SearchSide, 2, width - 3);
        var y0 = Math.Clamp(cursorY - SearchUp, 2, height - 3);
        var y1 = Math.Clamp(cursorY + SearchDown, 2, height - 3);
        if (x1 - x0 < 40 || y1 - y0 < 40)
        {
            return new ProbeResult(null, "reject", 0, 0, 0, "window-too-small");
        }

        var image = new Image(bgra, width, height, stride);
        var strict = ScanPale(image, x0, x1, y0, y1, cursorX, cursorY, strict: true);
        if (strict.Hit != null)
        {
            return strict with { Method = "pale-strict" };
        }

        // Inventory tips over busy chrome sometimes fail the strict navy ring.
        // Retry with relaxed surround, still requiring a pale icon square.
        var relaxed = ScanPale(image, x0, x1, y0, y1, cursorX, cursorY, strict: false);
        if (relaxed.Hit != null)
        {
            return relaxed with { Method = "pale-relaxed" };
        }

        // Live Crow/Wand: many pale runs, zero icons — navy surround fails over
        // inventory. Accept a pale square without navy ring, then estimate the box.
        var loose = ScanPaleLoose(image, x0, x1, y0, y1, cursorX, cursorY);
        if (loose.Hit != null)
        {
            return loose with { Method = "pale-loose" };
        }

        // Last resort: locate translucent navy tip chrome near the cursor, then
        // look for a pale icon inside that panel (inventory slot tips).
        var navy = ScanNavyPanel(image, x0, x1, y0, y1, cursorX, cursorY);
        if (navy.Hit != null)
        {
            return navy with { Method = "navy-chrome" };
        }

        return new ProbeResult(
            null,
            "miss",
            strict.PaleRuns + relaxed.PaleRuns + loose.PaleRuns,
            strict.Icons + relaxed.Icons + loose.Icons,
            strict.Boxed + relaxed.Boxed + loose.Boxed,
            $"strict={strict.Detail};relaxed={relaxed.Detail};loose={loose.Detail};navy={navy.Detail}");
    }

    private static ProbeResult ScanPale(
        Image image,
        int x0,
        int x1,
        int y0,
        int y1,
        int cursorX,
        int cursorY,
        bool strict)
    {
        Hit? best = null;
        var bestDistance = long.MaxValue;
        var paleRuns = 0;
        var icons = 0;
        var boxed = 0;
        for (var y = y0; y <= y1; y++)
        {
            var x = x0;
            while (x <= x1)
            {
                if (!image.Pale(x, y))
                {
                    x++;
                    continue;
                }

                var start = x;
                while (x <= x1 && image.Pale(x, y)) x++;
                var length = x - start;
                if (length is < 36 or > 170) continue;
                paleRuns++;
                var icon = Square(image, start, y, length, strict);
                if (icon == null) continue;
                icons++;
                var hit = Box(image, icon.Value, strict);
                if (hit == null)
                {
                    // Estimated box when navy margins fail over inventory chrome.
                    if (!strict) hit = EstimateBox(image, icon.Value);
                    if (hit == null) continue;
                }

                boxed++;
                var distance = DistToRect(cursorX, cursorY, hit.Value.Bounds);
                if (distance >= bestDistance) continue;
                best = hit;
                bestDistance = distance;
            }
        }

        return new ProbeResult(
            best,
            strict ? "pale-strict" : "pale-relaxed",
            paleRuns,
            icons,
            boxed,
            best == null ? "none" : $"dist={bestDistance}");
    }

    /// <summary>
    /// Pale icon square without the navy-ring checks — inventory chrome kills
    /// Square() for Crow/Wand (live: paleRuns≫0, icons=0).
    /// </summary>
    private static ProbeResult ScanPaleLoose(Image image, int x0, int x1, int y0, int y1, int cursorX, int cursorY)
    {
        Hit? best = null;
        var bestDistance = long.MaxValue;
        var paleRuns = 0;
        var icons = 0;
        var boxed = 0;
        for (var y = y0; y <= y1; y++)
        {
            var x = x0;
            while (x <= x1)
            {
                if (!image.Pale(x, y))
                {
                    x++;
                    continue;
                }

                var start = x;
                while (x <= x1 && image.Pale(x, y)) x++;
                var length = x - start;
                if (length is < 32 or > 180) continue;
                paleRuns++;
                var icon = SquareLoose(image, start, y, length);
                if (icon == null) continue;
                icons++;
                var hit = EstimateBox(image, icon.Value);
                if (hit == null) continue;
                boxed++;
                var distance = DistToRect(cursorX, cursorY, hit.Value.Bounds);
                if (distance >= bestDistance) continue;
                best = hit;
                bestDistance = distance;
            }
        }

        return new ProbeResult(
            best,
            "pale-loose",
            paleRuns,
            icons,
            boxed,
            best == null ? "none" : $"dist={bestDistance}");
    }

    private static ProbeResult ScanNavyPanel(Image image, int x0, int x1, int y0, int y1, int cursorX, int cursorY)
    {
        // Coarse navy seed near the cursor — tip chrome sits beside inventory slots.
        var seedX = -1;
        var seedY = -1;
        var bestSeed = long.MaxValue;
        for (var y = y0; y <= y1; y += 3)
        {
            for (var x = x0; x <= x1; x += 3)
            {
                if (!image.Navy(x, y)) continue;
                var d = DistPoint(cursorX, cursorY, x, y);
                if (d >= bestSeed) continue;
                bestSeed = d;
                seedX = x;
                seedY = y;
            }
        }

        if (seedX < 0)
        {
            return new ProbeResult(null, "navy-chrome", 0, 0, 0, "no-navy-seed");
        }

        // Expand a navy AABB from the seed (axis scan, not full flood — cheap).
        var left = seedX;
        var right = seedX;
        var top = seedY;
        var bottom = seedY;
        while (left > x0 && image.NavyColumn(left - 1, Math.Max(y0, seedY - 40), Math.Min(y1, seedY + 40)) > 0.35) left--;
        while (right < x1 && image.NavyColumn(right + 1, Math.Max(y0, seedY - 40), Math.Min(y1, seedY + 40)) > 0.35) right++;
        while (top > y0 && image.NavyRow(top - 1, left, right) > 0.35) top--;
        while (bottom < y1 && image.NavyRow(bottom + 1, left, right) > 0.35) bottom++;

        var panelW = right - left + 1;
        var panelH = bottom - top + 1;
        // Live 04a91df: ~100×71 navy blobs OCR as junk and settle wrong names.
        // Real item tips are much larger (icon + title + stats).
        if (panelW < 160 || panelH < 120)
        {
            return new ProbeResult(null, "navy-chrome", 0, 0, 0, $"panel-too-small {panelW}x{panelH}");
        }

        if (panelW < panelH * 0.45 || panelH < panelW * 0.35)
        {
            return new ProbeResult(null, "navy-chrome", 0, 0, 0, $"panel-aspect {panelW}x{panelH}");
        }

        // Pale icon required — never return a navy AABB alone (false inventory chrome).
        var scanBottom = Math.Min(bottom, top + Math.Max(90, panelH / 2));
        var inner = ScanPale(image, left, right, top, scanBottom, cursorX, cursorY, strict: false);
        if (inner.Hit != null)
        {
            return inner with
            {
                Method = "navy-chrome",
                Detail = $"panel={left},{top},{panelW}x{panelH};{inner.Detail}",
            };
        }

        return new ProbeResult(null, "navy-chrome", inner.PaleRuns, inner.Icons, inner.Boxed, $"no-pale-in-panel {panelW}x{panelH}");
    }

    private static long DistToRect(int cx, int cy, PixelRect r)
    {
        var dx = cx < r.X ? r.X - cx : (cx > r.Right ? cx - r.Right : 0);
        var dy = cy < r.Y ? r.Y - cy : (cy > r.Bottom ? cy - r.Bottom : 0);
        return (long)dx * dx + (long)dy * dy;
    }

    private static long DistPoint(int cx, int cy, int x, int y)
    {
        var dx = (long)(x - cx);
        var dy = (long)(y - cy);
        return dx * dx + dy * dy;
    }

    /// <summary>
    /// A pale run that is the top row of the icon square: navy above it,
    /// pale sides and bottom, and navy just outside the sides.
    /// </summary>
    private static PixelRect? Square(Image image, int x, int y, int length, bool strict)
    {
        var scale = length / IconUnit;
        var reach = Math.Max(2, (int)Math.Round(2 * scale));
        if (x - reach < 0 || y - reach < 0 || x + length + reach >= image.Width) return null;
        var navyAbove = strict ? 0.7 : 0.45;
        if (image.NavyRow(y - reach, x + reach, x + length - reach) < navyAbove) return null;

        var bottom = -1;
        var low = y + (int)(length * 0.85);
        var high = Math.Min(image.Height - reach - 1, y + (int)Math.Ceiling(length * 1.15));
        var paleFloor = strict ? 0.75 : 0.55;
        for (var row = high; row >= low; row--)
        {
            if (image.PaleRow(row, x + 1, x + length - 1) < paleFloor) continue;
            bottom = row;
            break;
        }

        if (bottom < 0) return null;
        var size = bottom - y + 1;
        var sizeSlack = strict ? 0.12 : 0.22;
        if (Math.Abs(size - length) > length * sizeSlack) return null;
        if (image.PaleColumn(x + 1, y, bottom) < paleFloor) return null;
        if (image.PaleColumn(x + length - 2, y, bottom) < paleFloor) return null;
        var sideNavy = strict ? 0.6 : 0.35;
        var sideNavyRight = strict ? 0.5 : 0.3;
        var belowNavy = strict ? 0.5 : 0.3;
        if (image.NavyColumn(x - reach, y + reach, bottom - reach) < sideNavy) return null;
        if (image.NavyColumn(x + length - 1 + reach, y + reach, bottom - reach) < sideNavyRight) return null;
        if (image.NavyRow(bottom + reach, x + reach, x + length - reach) < belowNavy) return null;
        return new PixelRect(x, y, length, size);
    }

    /// <summary>Pale square geometry only — no navy surround (Crow inventory tips).</summary>
    private static PixelRect? SquareLoose(Image image, int x, int y, int length)
    {
        if (x < 1 || y < 1 || x + length >= image.Width - 1) return null;
        var bottom = -1;
        var low = y + (int)(length * 0.7);
        var high = Math.Min(image.Height - 2, y + (int)Math.Ceiling(length * 1.3));
        for (var row = high; row >= low; row--)
        {
            if (image.PaleRow(row, x + 1, x + length - 1) < 0.4) continue;
            bottom = row;
            break;
        }

        if (bottom < 0) return null;
        var size = bottom - y + 1;
        if (Math.Abs(size - length) > length * 0.35) return null;
        if (image.PaleColumn(x + 1, y, bottom) < 0.35) return null;
        if (image.PaleColumn(x + length - 2, y, bottom) < 0.35) return null;
        return new PixelRect(x, y, length, size);
    }

    /// <summary>
    /// The box around the square. Left and top are fixed offsets. Right and
    /// bottom are where the empty margin strips stop being navy: the strip
    /// above the title and the strip left of the text. Over a navy background
    /// the edge cannot be seen, so the right edge falls back to the text.
    /// </summary>
    private static Hit? Box(Image image, PixelRect icon, bool strict)
    {
        var scale = icon.Width / IconUnit;
        int U(double units) => Math.Max(1, (int)Math.Round(units * scale));

        var left = icon.X - U(LeftFromIcon);
        var top = icon.Y - U(TopFromIcon);
        if (left < 0 || top < 0) return null;

        var marginTop = top + U(4);
        var marginBottom = top + U(11);
        var marginLeft = left + U(5);
        var marginRight = left + U(13);
        var navyFloor = strict ? 0.75 : 0.45;
        if (image.NavyBlock(marginLeft, marginRight, icon.Y, icon.Bottom - 1) < navyFloor) return null;
        if (image.NavyBlock(marginLeft, icon.Right - 1, marginTop, marginBottom) < navyFloor) return null;

        var rightCap = Math.Min(image.Width - 1, left + U(MaxWidth));
        var right = Edge(
            icon.Right + U(4),
            rightCap,
            U(4),
            x => image.NavyColumn(x, marginTop, marginBottom));
        if (right < 0)
        {
            var text = image.InkRight(icon.Right, rightCap, top + U(8), icon.Bottom - 1);
            right = Math.Min(rightCap, Math.Max(icon.Right + U(60), text + U(18)));
        }

        var bottomCap = Math.Min(image.Height - 1, top + U(MaxHeight));
        var bottom = Edge(
            icon.Bottom + U(4),
            bottomCap,
            U(4),
            y => image.NavyRow(y, marginLeft, marginRight));
        if (bottom < 0) bottom = Math.Min(bottomCap, icon.Bottom + U(30));

        var bounds = new PixelRect(left, top, right - left, bottom - top);
        var titleX = left + U(10);
        var titleY = top + U(12);
        var title = new PixelRect(titleX, titleY, Math.Max(1, right - U(6) - titleX), Math.Max(1, icon.Y - U(3) - titleY));
        return new Hit(bounds, title, icon);
    }

    private static Hit? EstimateBox(Image image, PixelRect icon)
    {
        var scale = icon.Width / IconUnit;
        int U(double units) => Math.Max(1, (int)Math.Round(units * scale));
        var left = icon.X - U(LeftFromIcon);
        var top = icon.Y - U(TopFromIcon);
        if (left < 0 || top < 0) return null;
        var right = Math.Min(image.Width - 1, left + U(280));
        // Tall Maple Shine / Crow tips need the body under the icon for rolled OCR.
        var bottom = Math.Min(image.Height - 1, Math.Max(icon.Bottom + U(220), top + U(320)));
        var text = image.InkRight(icon.Right, right, top + U(8), icon.Bottom - 1);
        right = Math.Min(right, Math.Max(icon.Right + U(60), text + U(18)));
        var bounds = new PixelRect(left, top, right - left, bottom - top);
        var titleX = left + U(10);
        var titleY = top + U(12);
        var title = new PixelRect(titleX, titleY, Math.Max(1, right - U(6) - titleX), Math.Max(1, icon.Y - U(3) - titleY));
        return new Hit(bounds, title, icon);
    }

    /// <summary>
    /// The first position where most of the next <paramref name="window"/>
    /// steps are not navy. -1 when it stays navy.
    /// </summary>
    private static int Edge(int from, int to, int window, Func<int, double> navy)
    {
        for (var at = from; at + window <= to; at++)
        {
            if (navy(at) >= 0.3) continue;
            var outside = 0;
            for (var step = 0; step < window; step++)
            {
                if (navy(at + step) < 0.3) outside++;
            }

            if (outside * 4 >= window * 3) return at;
        }

        return -1;
    }

    private sealed class Image(byte[] bgra, int width, int height, int stride)
    {
        public int Width => width;
        public int Height => height;

        /// <summary>The opaque lavender-gray behind the item icon.</summary>
        public bool Pale(int x, int y)
        {
            var i = y * stride + x * 4;
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            return r + g + b >= 450 && max - min <= 50 && b + 12 >= r && b + 12 >= g;
        }

        /// <summary>
        /// Tooltip navy over any background: about 0.81 × (31, 31, 78)/0.81
        /// plus 0.19 × background, with room for JPEG and scaling.
        /// </summary>
        public bool Navy(int x, int y)
        {
            var i = y * stride + x * 4;
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            return r is >= 14 and <= 100
                && g is >= 14 and <= 100
                && b is >= 58 and <= 145
                && b >= Math.Max(r, g) + 4;
        }

        public bool Ink(int x, int y)
        {
            var i = y * stride + x * 4;
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            return r + g + b >= 390 || Math.Max(r, Math.Max(g, b)) >= 190;
        }

        public double PaleRow(int y, int x0, int x1) => Fraction(x0, x1, x => Pale(x, y));
        public double PaleColumn(int x, int y0, int y1) => Fraction(y0, y1, y => Pale(x, y));
        public double NavyRow(int y, int x0, int x1) => y < 0 || y >= height ? 0 : Fraction(x0, x1, x => Navy(x, y));
        public double NavyColumn(int x, int y0, int y1) => x < 0 || x >= width ? 0 : Fraction(y0, y1, y => Navy(x, y));

        public double NavyBlock(int x0, int x1, int y0, int y1)
        {
            if (x0 < 0 || y0 < 0 || x1 >= width || y1 >= height || x1 < x0 || y1 < y0) return 0;
            var hits = 0;
            var seen = 0;
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    seen++;
                    if (Navy(x, y)) hits++;
                }
            }

            return hits / (double)seen;
        }

        public int InkRight(int x0, int x1, int y0, int y1)
        {
            for (var x = Math.Min(x1, width - 1); x >= x0; x--)
            {
                for (var y = Math.Max(0, y0); y <= Math.Min(y1, height - 1); y++)
                {
                    if (Ink(x, y)) return x;
                }
            }

            return x0;
        }

        private double Fraction(int from, int to, Func<int, bool> test)
        {
            if (to < from) return 0;
            var hits = 0;
            for (var at = from; at <= to; at++)
            {
                if (test(at)) hits++;
            }

            return hits / (double)(to - from + 1);
        }
    }
}
