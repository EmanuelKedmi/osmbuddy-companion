using MarketNotes.Companion.Overlay;
using Xunit;

namespace MarketNotes.Companion.Tests;

public class MobHoverTimingTests
{
    [Fact]
    public void Status_line_names_ocr_rank_drops_and_show()
    {
        var timing = new MobHoverTiming
        {
            Name = "Orange Mushroom",
            Candidates = 1,
            OcrMs = 140,
            RankMs = 2,
            RecognizeMs = 155,
            DropsMs = 1,
            ComposeMs = 1,
            ShowMs = 12,
            BindMs = 14,
            CardShown = true,
        };

        Assert.Equal("Orange Mushroom · 169ms · ocr 140 rank 2 drops 1 show 12", timing.StatusLine());
        Assert.Contains("ocr=140", timing.LogLine(), StringComparison.Ordinal);
        Assert.Contains("drops=1", timing.LogLine(), StringComparison.Ordinal);
    }

    [Fact]
    public void Hold_path_status_skips_recognize_noise()
    {
        var timing = new MobHoverTiming
        {
            Name = "Orange Mushroom",
            FromHold = true,
            CardShown = true,
            BindMs = 8,
            DropsMs = 1,
            ShowMs = 6,
        };

        Assert.Equal("Orange Mushroom · hold · bind 8ms (drops 1 show 6)", timing.StatusLine());
    }
}
