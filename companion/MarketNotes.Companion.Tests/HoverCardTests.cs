using System.Drawing;
using System.Drawing.Imaging;
using MarketNotes.Companion.Overlay;
using MarketNotes.Companion.Scanning;
using Xunit;
using Xunit.Abstractions;

namespace MarketNotes.Companion.Tests;

public class HoverCardTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    [Fact]
    public void Price_trend_names_the_low_the_latest_and_the_high()
    {
        var read = new HoverRead
        {
            ItemName = "Scroll for Claw for ATT 60%",
            Quote = PriceCatalog.Lookup("Scroll for Claw for ATT 60%"),
            ListingPrices = [400_000, 1_200_000, 2_000_000],
            Trend =
            [
                Point("2026-01-01T00:00:00.0000000Z", 400_000),
                Point("2026-06-01T00:00:00.0000000Z", 2_000_000),
                Point("2026-03-01T00:00:00.0000000Z", 1_200_000),
            ],
        };

        var card = HoverSections.Compose(read, _ => true, _ => false);

        Assert.NotNull(card);
        Assert.Equal("Scroll for Claw for ATT 60%", card.ItemName);
        var trend = Assert.Single(card.Sections, section => section.Id == "price-trend");
        Assert.Contains(trend.Lines, line => line.Text == "Discord market · sold · 2,000,000");
        Assert.Contains(trend.Lines, line => line.Text == "Median listing · 1,200,000");
        Assert.Contains(trend.Lines, line => line.Text == "Median sales · none yet");
        Assert.Contains(trend.Lines, line => line.Text == "Low 400,000 · latest 2,000,000 · high 2,000,000");
        Assert.Equal(new[] { 0d, 0.5, 1d }, trend.Trend);
    }

    [Fact]
    public void Median_listing_and_sales_leave_out_exaggerated_prices()
    {
        var read = new HoverRead
        {
            ItemName = "Scroll for Claw for ATT 60%",
            Quote = PriceCatalog.Lookup("Scroll for Claw for ATT 60%"),
            ListingPrices = [400_000, 1_200_000, 2_000_000, 1_000_000_000],
            SalePrices = [900_000, 1_100_000, 2_147_483_647, 1],
            Trend =
            [
                Point("2026-01-01T00:00:00.0000000Z", 400_000),
                Point("2026-03-01T00:00:00.0000000Z", 1_200_000),
                Point("2026-04-01T00:00:00.0000000Z", 2_000_000),
                Point("2026-06-01T00:00:00.0000000Z", 1_000_000_000),
                Sale("2026-02-01T00:00:00.0000000Z", 900_000),
                Sale("2026-02-15T00:00:00.0000000Z", 1_100_000),
                Sale("2026-05-01T00:00:00.0000000Z", 2_147_483_647),
                Sale("2026-05-02T00:00:00.0000000Z", 1),
            ],
        };

        var trend = Assert.Single(HoverSections.Compose(read, _ => true, _ => false)!.Sections, section => section.Id == "price-trend");
        Assert.Contains(trend.Lines, line => line.Text == "Median listing · 1,200,000");
        Assert.Contains(trend.Lines, line => line.Text == "Median sales · 1,000,000");
        Assert.Contains(trend.Lines, line => line.Text == "Low 400,000 · latest 2,000,000 · high 2,000,000");
        Assert.DoesNotContain(trend.Lines, line => line.Text.Contains("1,000,000,000", StringComparison.Ordinal));

        Assert.Null(PriceMedian.Of([1L, 50_000_000L]));
        Assert.Equal(500_000, PriceMedian.Of([100L, 400_000L, 500_000L, 600_000L]));
        Assert.Equal(5_100, PriceMedian.Of([4_800L, 5_000, 5_000, 5_200, 5_400, 5_600, 20_000_000, 500_000_000]));
        Assert.Equal(2_250_000, PriceMedian.Of([1_000_000L, 1_200_000, 1_500_000, 2_000_000, 2_500_000, 3_000_000, 4_000_000, 8_000_000]));
    }

    [Fact]
    public void The_website_scan_supplies_listing_and_sale_prices()
    {
        const string json = """
            {
              "ok": true,
              "scan": {
                "shops": [
                  {
                    "open": true,
                    "lines": [
                      { "item": "DEX Crystal Ore", "priceEach": 4000, "status": "listed" },
                      { "item": "DEX Crystal Ore", "priceEach": 6000, "status": "listed" },
                      { "item": "DEX Crystal Ore", "priceEach": 1000000000, "status": "listed" },
                      { "item": "DEX Crystal Ore", "priceEach": 9000, "status": "deleted" }
                    ]
                  },
                  {
                    "open": false,
                    "lines": [ { "item": "DEX Crystal Ore", "priceEach": 50000, "status": "listed" } ]
                  }
                ],
                "sold": [
                  { "item": "DEX Crystal Ore", "priceEach": 3500 },
                  { "item": "DEX Crystal Ore", "priceEach": 4500 },
                  { "item": "DEX Crystal Ore", "priceEach": 1 }
                ]
              }
            }
            """;

        var items = FmMarket.Read(json);
        var ore = items[FmMarket.Key("dex crystal ore")];
        Assert.Equal(5_000, PriceMedian.Of(ore.Listings));
        Assert.Equal(4_000, PriceMedian.Of(ore.Sales));
        Assert.Contains(1_000_000_000, ore.Listings);
        Assert.DoesNotContain(50_000, ore.Listings);
        Assert.DoesNotContain(9_000, ore.Listings);

        var direct = FmMarket.ReadItem("""{"ok":true,"listings":[4000,6000],"sales":[3500]}""", "DEX Crystal Ore");
        Assert.Equal([4000L, 6000L], direct.Listings);
        Assert.Equal([3500L], direct.Sales);
    }

    [Fact]
    public void Shops_stay_collapsed_until_the_card_is_expanded()
    {
        var read = ReadWithShop();
        var collapsed = HoverSections.Compose(read, _ => true, _ => false);
        var shops = Assert.Single(collapsed!.Sections, section => section.Id == "active-shops");
        Assert.Equal("1 active shop", Assert.Single(shops.Lines).Text);
        Assert.True(shops.CanExpand);
        Assert.Equal("Show shops", shops.ExpandLabel);

        var open = HoverSections.Compose(read, _ => true, id => id == "active-shops");
        var expanded = Assert.Single(open!.Sections, section => section.Id == "active-shops");
        Assert.Contains(expanded.Lines, line => line.Text == "Kate · Scrolls · Free Market<1> · 1,500,000 × 2");
        Assert.Equal("Hide shops", expanded.ExpandLabel);
    }

    [Fact]
    public void Gear_rolls_render_as_a_stats_table_ahead_of_pricing()
    {
        var bare = HoverSections.Compose(ReadWithShop(), _ => true, _ => false);
        Assert.DoesNotContain(bare!.Sections, section => section.Id == "gear-rolls");

        var read = ReadWithShop();
        read.Rolls =
        [
            new GearRoll("STR", 3, 6, 9, Rolled: 8),
            new GearRoll("DEX", 1, 2, 4),
        ];
        var card = HoverSections.Compose(read, _ => true, _ => false);
        Assert.Equal(["gear-rolls", "price-trend", "active-shops"], card!.Sections.Select(section => section.Id));
        Assert.Equal("Pricing", Assert.Single(card.Sections, section => section.Id == "price-trend").Title);
        var rolls = Assert.Single(card.Sections, section => section.Id == "gear-rolls");
        Assert.Equal("STATS", rolls.Title);
        Assert.Empty(rolls.Lines);
        Assert.Equal(2, rolls.Stats.Count);
        Assert.Equal("STR", rolls.Stats[0].Stat);
        Assert.Equal("3~9", rolls.Stats[0].Range);
        Assert.Equal(6, rolls.Stats[0].Average);
        Assert.Equal(8, rolls.Stats[0].Rolled);
        Assert.Equal("(+2)", rolls.Stats[0].Delta);
        Assert.Equal(5 / 6d, rolls.Stats[0].Needle, 5);
        Assert.Equal("DEX", rolls.Stats[1].Stat);
        Assert.Equal("1~4", rolls.Stats[1].Range);
        Assert.Null(rolls.Stats[1].Rolled);
        Assert.Null(rolls.Stats[1].Delta);
        // Main: unknown roll still gets orange at catalog average.
        Assert.Equal(1 / 3d, rolls.Stats[1].Needle, 5);

        var wand = GearRolls.For("Maple Shine Wand");
        Assert.Contains(wand, roll => roll == new GearRoll("Magic Attack", 75, 80, 85));
        var withRoll = TooltipStats.Apply(wand, new Dictionary<string, int> { ["Magic Attack"] = 78 });
        var mad = Assert.Single(withRoll, roll => roll.Stat == "Magic Attack");
        Assert.Equal(78, mad.Rolled);
        var madRow = Assert.Single(HoverSections.Compose(new HoverRead
        {
            ItemName = "Maple Shine Wand",
            Rolls = withRoll,
        }, id => id == "gear-rolls", _ => false)!.Sections).Stats
            .Single(row => row.Stat == "Magic Attack");
        Assert.Equal("75~85", madRow.Range);
        Assert.Equal(80, madRow.Average);
        Assert.Equal("(-2)", madRow.Delta);
        Assert.Equal(0.3, madRow.Needle, 5);

        var orientican = GearRolls.For("Blue Orientican");
        Assert.Contains(orientican, roll => roll == new GearRoll("STR", 0, 1, 2));
        Assert.Contains(orientican, roll => roll == new GearRoll("DEX", 3, 4, 5));
        Assert.Contains(orientican, roll => roll == new GearRoll("Weapon Def", 58, 65, 72));
        var khanjar = GearRolls.For("Khanjar");
        Assert.Contains(khanjar, roll => roll == new GearRoll("Weapon Attack", 6, 7, 8));
        Assert.Contains(khanjar, roll => roll == new GearRoll("LUK", 0, 1, 2));
        Assert.Empty(GearRolls.For("Scroll for Claw for ATT 60%"));
        Assert.Empty(GearRolls.For("Diamond Ore"));
        Assert.Equal(5, GearRolls.Span(85, 5));
        Assert.Equal(7, GearRolls.Span(65, 10));
    }

    [Fact]
    public void Tooltip_stat_lines_become_rolled_numbers()
    {
        var rolled = TooltipStats.FromLines(
        [
            "Khanjar",
            "REQ LEV : 80",
            "CATEGORY : SHIELD",
            "LUK : +1",
            "WEAPON ATTACK : 8",
            "WEAPON DEF : 2",
            "MAGIC DEF : 1",
            "Magic Attack +78",
            "NUMBER OF UPGRADES AVAILABLE : 7",
        ]);
        Assert.Equal(1, rolled["LUK"]);
        Assert.Equal(8, rolled["Weapon Attack"]);
        Assert.Equal(2, rolled["Weapon Def"]);
        Assert.Equal(1, rolled["Magic Def"]);
        Assert.Equal(78, rolled["Magic Attack"]);
        Assert.False(rolled.ContainsKey("HP"));
        Assert.False(rolled.ContainsKey("INT")); // REQ LEV must not become a roll

        // REQ INT / REQ STR are requirements, not rolled catalog stats.
        var reqOnly = TooltipStats.FromLines(
        [
            "Maple Shine Wand",
            "REQ LEV : 64",
            "REQ INT : 128",
            "REQ STR : 40",
            "WEAPON ATTACK : 52",
            "INT : 1",
        ]);
        Assert.Equal(52, reqOnly["Weapon Attack"]);
        Assert.Equal(1, reqOnly["INT"]);
        Assert.False(reqOnly.ContainsKey("STR"));

        // Glued OCR / soft Attack spelling from tall-tip enrich.
        var glued = TooltipStats.FromLines(["Weapon Attck : 52 Magic Attack : 80 Max HP : 95"]);
        Assert.Equal(52, glued["Weapon Attack"]);
        Assert.Equal(80, glued["Magic Attack"]);
        Assert.Equal(95, glued["HP"]);

        // Split label / value lines from tip-body OCR.
        var split = TooltipStats.FromLines(["WEAPON ATTACK", ": 52", "MAGIC ATTACK", "80", "LUK :", "+3"]);
        Assert.Equal(52, split["Weapon Attack"]);
        Assert.Equal(80, split["Magic Attack"]);
        Assert.Equal(3, split["LUK"]);

        // Tall Maple Shine Wand tip — merge incomplete band OCRs (live: only MP).
        var wand = GearRolls.For("Maple Shine Wand");
        Assert.Equal(5, wand.Count);
        var merged = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        TooltipStats.MergeInto(merged, TooltipStats.FromLines(["MP : 91"]), wand);
        TooltipStats.MergeInto(
            merged,
            TooltipStats.FromLines(["WEAPON ATTACK : 52", "MAGIC ATTACK : 80", "INT : 1", "Max HP : 100"]),
            wand);
        Assert.Equal(5, merged.Count);
        Assert.Equal(52, merged["Weapon Attack"]);
        Assert.Equal(80, merged["Magic Attack"]);
        Assert.Equal(1, merged["INT"]);
        Assert.Equal(100, merged["HP"]);
        Assert.Equal(91, merged["MP"]);
        var applied = TooltipStats.Apply(wand, merged);
        Assert.All(applied, row => Assert.NotNull(row.Rolled));

        // Live d103eef mangled tip-body OCR still yields multi-stat rolls.
        var mangled = TooltipStats.FromLines(
        [
            "Maple Shine Wand",
            "REQLEV:",
            "REQ STR",
            "EAPON ATTACK : 52",
            "Iagic Attack : 78",
            "INT : 1",
            "Max HP : 95",
            "MP : 91",
        ]);
        Assert.Equal(52, mangled["Weapon Attack"]);
        Assert.Equal(78, mangled["Magic Attack"]);
        Assert.Equal(1, mangled["INT"]);
        Assert.Equal(95, mangled["HP"]);
        Assert.Equal(91, mangled["MP"]);
        var mangledApplied = TooltipStats.Apply(wand, mangled);
        var rows = HoverSections.Compose(
            new HoverRead { ItemName = "Maple Shine Wand", Rolls = mangledApplied },
            id => id == "gear-rolls",
            _ => false)!.Sections.Single().Stats;
        Assert.Equal(5, rows.Count);
        Assert.All(rows, row => Assert.NotNull(row.Rolled));
        // Needles must leave average when the roll is not the catalog average.
        var watk = Assert.Single(rows, row => row.Stat == "Weapon Attack");
        Assert.NotEqual(0.5, watk.Needle, 3);
        var mad = Assert.Single(rows, row => row.Stat == "Magic Attack");
        Assert.NotEqual(0.5, mad.Needle, 3);
    }

    [Fact]
    public void A_disabled_section_is_left_out_of_the_card()
    {
        var card = HoverSections.Compose(ReadWithShop(), id => id != "price-trend", _ => false);
        Assert.DoesNotContain(card!.Sections, section => section.Id == "price-trend");
        Assert.Contains(card.Sections, section => section.Id == "active-shops");
    }

    [Fact]
    public void The_card_flips_to_the_left_when_the_right_side_would_leave_the_client()
    {
        var beside = NotesLayout.BesideTooltip(700, 40, 80, 120, 800, 600, 260, 180);
        Assert.Equal(700 - 8 - 260, beside.X);
        Assert.Equal(40, beside.Y);

        var room = NotesLayout.BesideTooltip(20, 40, 80, 120, 800, 600, 260, 180);
        Assert.Equal(20 + 80 + 8, room.X);

        var panel = NotesLayout.Panel(800, 600, 280, 200);
        Assert.Equal(800 - 280 - 16, panel.X);
        Assert.Equal(16, panel.Y);
    }

    [Theory]
    [InlineData("tooltip-diamond-ore.jpg", 586, 282, 589, 286, 868, 410)]
    [InlineData("tooltip-power-elixir.png", 288, 482, 290, 494, 760, 698)]
    [InlineData("tooltip-khanjar.png", 236, 198, 234, 201, 620, 640)]
    [InlineData("tooltip-red-sauna-robe.jpg", 490, 520, 492, 522, 737, 786)]
    [InlineData("tooltip-dex-crystal-ore.jpg", 230, 310, 238, 236, 700, 398)]
    public void The_item_tooltip_is_found_by_its_icon_square_over_any_background(
        string fixture, int cursorX, int cursorY, int left, int top, int right, int bottom)
    {
        var (pixels, width, height) = LoadFixture(fixture);
        var hit = ItemTooltipFinder.Find(pixels, width, height, width * 4, cursorX, cursorY);

        Assert.NotNull(hit);
        _output.WriteLine($"{fixture}: bounds {hit.Value.Bounds} icon {hit.Value.Icon} title {hit.Value.Title}");
        var slack = (int)Math.Ceiling(6 * hit.Value.Icon.Width / 64.0);
        Assert.InRange(hit.Value.Bounds.X, left - slack, left + slack);
        Assert.InRange(hit.Value.Bounds.Y, top - slack, top + slack);
        Assert.InRange(hit.Value.Bounds.Right, right - slack, right + slack);
        Assert.InRange(hit.Value.Bounds.Bottom, bottom - slack, bottom + slack);
        Assert.True(hit.Value.Title.Bottom <= hit.Value.Icon.Y);
        Assert.True(hit.Value.Title.Y > hit.Value.Bounds.Y);
    }

    [Fact]
    public void The_title_band_becomes_black_letters_on_white()
    {
        var (pixels, width, height) = LoadFixture("tooltip-red-sauna-robe.jpg");
        var hit = ItemTooltipFinder.Find(pixels, width, height, width * 4, 490, 520)!.Value;
        var ink = TooltipTitle.Ink(pixels, width, height, width * 4, hit.Title, 2);

        var dark = 0;
        for (var i = 0; i < ink.Bgra.Length; i += 4)
        {
            if (ink.Bgra[i] == 0) dark++;
        }

        Assert.Equal(hit.Title.Width * 2 + 16, ink.Width);
        Assert.InRange(dark, 400, ink.Width * ink.Height / 5);
    }

    [Theory]
    [InlineData("tooltip-diamond-ore.jpg", 560)]
    [InlineData("tooltip-red-sauna-robe.jpg", 480)]
    public void Inventory_slots_speech_bubbles_and_the_night_sky_are_not_a_tooltip(string fixture, int keepWidth)
    {
        var (pixels, width, height) = LoadFixture(fixture);
        var left = new byte[keepWidth * height * 4];
        for (var y = 0; y < height; y++)
        {
            Buffer.BlockCopy(pixels, y * width * 4, left, y * keepWidth * 4, keepWidth * 4);
        }

        for (var y = 40; y < height; y += 120)
        {
            for (var x = 40; x < keepWidth; x += 120)
            {
                Assert.Null(ItemTooltipFinder.Find(left, keepWidth, height, keepWidth * 4, x, y));
            }
        }
    }

    [Fact]
    public void The_title_line_is_the_item_and_a_stat_line_is_not()
    {
        Assert.Equal(
            "Scroll for Claw for ATT 60%",
            TooltipName.FromLines(["Scroll for Claw for ATT 60%", "Weapon Attack +3"]));
        Assert.Equal(
            "Scroll for Claw for ATT 60%",
            TooltipName.FromLines(["Weapon Attack +3", "Scroll for Claw for ATT 60%"]));
        Assert.Equal("Mystery Widget", TooltipName.FromLines(["Mystery Widget"]));
        Assert.Equal("Red Sauna Robe", TooltipName.FromLines(["Red Sauna Robe (+8)"]));
        Assert.Equal("DEX Crystal Ore", TooltipName.FromLines(["DEX Crystal Ore", "An ore of a crystal that possesses dexterity."]));
        Assert.Equal("LUK Crystal Ore", TooltipName.FromLines(["LUK : +1", "LUK Crystal Ore"]));
        Assert.Equal("Speed Potion", TooltipName.FromLines(["Speed Potion"]));
        Assert.Equal("Scroll for Claw for ATT 60%", TooltipName.FromLines(["CATEGORY : OVERALL", "Scroll for Claw for ATT 60%"]));
        Assert.Null(TooltipName.FromLines(["(OCR failed: IOException)"]));

        // Live 04a91df navy-chrome junk must not settle to “Khan”.
        Assert.Equal("Maple Shine Wand", TooltipName.FromLines(["Maole f"]));
        Assert.Equal("Maple Shine Wand", TooltipName.FromLines(["__M@Dle S"]));
        Assert.Equal("Maple Shine Wand", TooltipName.FromLines(["Maple Shine Wand"]));
        Assert.Equal("Maple Shine Wand", TooltipName.FromLines(["Maple Shine Vvrand"]));
        Assert.Equal("Golden Crow", TooltipName.FromLines(["GoIden Crow"]));
        Assert.Equal("Golden Crow", TooltipName.FromLines(["Golden Crow"]));
        Assert.Equal("Golden Crow", TooltipName.FromLines(["Crow"]));
        Assert.Equal("Golden Crow", TooltipName.FromLines(["Cr0w"]));
        Assert.False(TooltipName.LooksLike("Maole f", "Khan"));
        Assert.False(TooltipName.LooksLike("__M@Dle S", "Khanjar"));
        // Short / distant recover stays raw (NameHold will not instant-trust it).
        Assert.Equal("Khan", TooltipName.FromLines(["Khan"]));

        // Live phantom 97de210: chat / quest / Notes UI must not become Wand.
        Assert.NotEqual("Maple Shine Wand", TooltipName.FromLines(["Maple888 :"]));
        Assert.NotEqual("Maple Shine Wand", TooltipName.FromLines(["Maple Claws has asked you"]));
        Assert.NotEqual("Maple Shine Wand", TooltipName.FromLines(["Maple Buddy st", "Repositories"]));
        Assert.True(TooltipName.LooksLikeItemTooltip(["Maple Shine Wand", "REQ LEV 64", "REQ STR : 0"]));
        Assert.False(TooltipName.LooksLikeItemTooltip(["Maple888 :", "Ma le888"]));
        Assert.True(TooltipName.LooksLikeNotesCard("Maple Shine Wand|STATS|Median listing|Active shops|Pricing|NPC · 230,000"));
        Assert.False(TooltipName.LooksLikeItemTooltip(["Maple Shine Wand", "STATS", "Median listing", "Active shops"]));

        // Live 82192bb: battle HUD must not become an item title.
        Assert.Null(TooltipName.FromLines(["Mob:", "Exp:", "Meso:"]));
        Assert.Null(TooltipName.FromLines(["Mobi", "Expt"]));
        Assert.True(TooltipName.IsBattleChrome("Mob: 263 (5/m)"));
        Assert.True(TooltipName.IsBattleChrome("Meso"));
        Assert.False(TooltipName.CanBindItem("Mobi"));
        Assert.False(TooltipName.CanBindItem("Exp:"));
        Assert.True(TooltipName.CanBindItem("Maple Shine Wand"));
        Assert.True(TooltipName.CanBindItem("Golden Crow"));
        Assert.Equal("Maple Shine Wand", TooltipName.FromLines(["Mob:", "Maole Shine Wand"]));
    }

    [Fact]
    public void A_new_shop_price_stays_on_the_trend_and_only_the_new_ask_is_active()
    {
        var path = Path.Combine(Path.GetTempPath(), "hover-market-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var market = new HoverMarket(path);
            var first = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var second = first.AddDays(10);
            market.ObserveShop("Scroll for Claw for ATT 60%", "Kate", "Scrolls · Free Market<1>", 400_000, 1, first, sample: false);
            market.ObserveShop("Scroll for Claw for ATT 60%", "Kate", "Scrolls · Free Market<1>", 400_000, 3, first.AddDays(1), sample: false);
            market.ObserveShop("Scroll for Claw for ATT 60%", "Kate", "Scrolls · Free Market<1>", 1_500_000, 2, second, sample: false);
            market.ObserveSale("Scroll for Claw for ATT 60%", 900_000, first.AddDays(2), sample: false);
            market.ObserveShop("[Sample] Scroll", "Kate", "FM", 1, 1, first, sample: false);
            market.Save();

            var trend = market.Trend("Scroll for Claw for ATT 60%");
            Assert.Equal([400_000L, 900_000L, 1_500_000L], trend.Select(point => point.PriceEach));
            var active = Assert.Single(market.ActiveShops("scroll for claw for att 60%"));
            Assert.Equal(1_500_000, active.PriceEach);
            Assert.Equal(2, active.Quantity);

            market.CloseOwner("Kate");
            market.Save();
            Assert.Empty(market.ActiveShops("Scroll for Claw for ATT 60%"));

            var loaded = new HoverMarket(path);
            Assert.Empty(loaded.ActiveShops("Scroll for Claw for ATT 60%"));
            Assert.Equal(3, loaded.Trend("Scroll for Claw for ATT 60%").Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Notes_open_and_close_without_dropping_a_section()
    {
        var ui = new InGameUi();
        Assert.False(ui.Open);
        ui.Toggle();
        Assert.True(ui.Open);
        ui.SetEnabled("gear-rolls", false);
        Assert.False(ui.IsEnabled("gear-rolls"));
        ui.Toggle();
        Assert.False(ui.Open);
        Assert.True(ui.AnyEnabled);
        Assert.True(ui.IsEnabled("price-trend"));
        Assert.Contains(ui.Options, option => option.Id == "gear-rolls");
    }

    [Fact]
    public void The_card_waits_until_the_item_name_has_settled()
    {
        var hold = new NameHold();
        var reads = 0;
        string Read()
        {
            reads++;
            return reads == 1 ? "Dia" : "Diamond Ore";
        }

        Assert.Null(hold.Ready(1, frame: 1, Read));
        Assert.Null(hold.Ready(1, frame: 1, Read));
        Assert.Equal("Dia", hold.Ready(1, frame: 2, Read));
        // New tip pixels + trusted catalog name replace the short pending settle.
        Assert.Equal("Diamond Ore", hold.Ready(2, frame: 3, Read));
        Assert.Equal("Diamond Ore", hold.Ready(2, frame: 4, Read));
        Assert.Equal(3, reads);

        // Catalog / equip names settle on the first read (Crow/Wand path).
        var flicker = new NameHold();
        Assert.Equal("Diamond Ore", flicker.Ready(1, frame: 1, () => "Diamond Ore"));
        Assert.Equal("Diamond Ore", flicker.Ready(2, frame: 2, () => "Diamond Ore"));
        Assert.Equal("Diamond Ore", flicker.Ready(3, frame: 3, () => null));

        var retry = new NameHold();
        Assert.Null(retry.Ready(1, frame: 1, () => null));
        Assert.Equal("Diamond Ore", retry.Ready(1, frame: 2, () => "Diamond Ore"));
        Assert.Equal("Diamond Ore", retry.Ready(1, frame: 3, () => null));

        foreach (var equip in new[] { "Golden Crow", "Maple Shine Wand" })
        {
            var fast = new NameHold();
            Assert.Equal(equip, fast.Ready(10, frame: 1, () => equip));
            Assert.True(GearRolls.For(equip).Count > 0);
        }
    }

    private static HoverRead ReadWithShop() => new()
    {
        ItemName = "Scroll for Claw for ATT 60%",
        Quote = PriceCatalog.Lookup("Scroll for Claw for ATT 60%"),
        Shops =
        [
            new HoverShop
            {
                Item = "Scroll for Claw for ATT 60%",
                Owner = "Kate",
                Place = "Scrolls · Free Market<1>",
                PriceEach = 1_500_000,
                Quantity = 2,
                At = "2026-06-01T00:00:00.0000000Z",
                Open = true,
            },
        ],
    };

    private static HoverPricePoint Point(string at, long price) => new()
    {
        Item = "Scroll for Claw for ATT 60%",
        PriceEach = price,
        At = at,
        Kind = "shop",
    };

    private static HoverPricePoint Sale(string at, long price) => new()
    {
        Item = "Scroll for Claw for ATT 60%",
        PriceEach = price,
        At = at,
        Kind = "sold",
    };

#pragma warning disable CA1416
    private static (byte[] Pixels, int Width, int Height) LoadFixture(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        using var bitmap = new Bitmap(path);
        var width = bitmap.Width;
        var height = bitmap.Height;
        var pixels = new byte[width * height * 4];
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width * 4, width * 4);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return (pixels, width, height);
    }
#pragma warning restore CA1416

    [Fact]
    public void Equip_card_opens_with_stats_when_market_listings_are_empty()
    {
        foreach (var name in new[] { "Golden Crow", "Maple Shine Wand" })
        {
            var rolls = GearRolls.For(name);
            Assert.True(rolls.Count > 0, name + " should have catalog rolls");
            var read = new HoverRead
            {
                ItemName = name,
                Quote = PriceCatalog.Lookup(name),
                Rolls = rolls,
                ListingPrices = [],
                SalePrices = [],
                Trend = [],
                Shops = [],
                MarketStatus = null,
            };
            var card = HoverSections.Compose(read, _ => true, _ => false);
            Assert.NotNull(card);
            Assert.Contains(card!.Sections, section => section.Id == "gear-rolls");
            Assert.Contains(card.Sections, section => section.Id == "price-trend");
            var stats = Assert.Single(card.Sections, section => section.Id == "gear-rolls");
            Assert.All(stats.Stats, row =>
            {
                Assert.Null(row.Rolled);
                // Orange at average until enrich lands (same as main / v1.0.23).
                Assert.InRange(row.Needle, 0, 1);
            });
            var pricing = Assert.Single(card.Sections, section => section.Id == "price-trend");
            Assert.Contains(
                pricing.Lines,
                line => line.Text.Contains("none yet", StringComparison.Ordinal)
                    || line.Text.Contains("NPC", StringComparison.Ordinal)
                    || line.Text.Contains("No listed", StringComparison.Ordinal)
                    || line.Text.Contains("database", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Card_still_opens_when_only_stats_enabled_and_quote_is_missing()
    {
        var rolls = GearRolls.For("Maple Shine Wand");
        var card = HoverSections.Compose(new HoverRead
        {
            ItemName = "Maple Shine Wand",
            Quote = PriceQuote.Missing,
            Rolls = rolls,
        }, id => id == "gear-rolls", _ => false);
        Assert.NotNull(card);
        Assert.Equal(["gear-rolls"], card!.Sections.Select(section => section.Id));
    }
}
