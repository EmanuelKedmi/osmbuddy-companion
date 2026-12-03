using MarketNotes.Companion.Overlay;
using MarketNotes.Companion.Scanning;
using Xunit;

namespace MarketNotes.Companion.Tests;

public class MapMonsterRosterTests
{
    [Fact]
    public void OnMap_lists_orange_mushroom_maps_with_stats_and_drops()
    {
        var mob = Assert.Single(MobCatalog.OnMap(1000001), row => row.Name == "Orange Mushroom");
        Assert.Equal(1210102, mob.Id);
        Assert.True(mob.Level > 0);
        Assert.True(mob.Hp > 0);
        var drops = MobDrops.For(mob);
        Assert.NotEmpty(drops);
        Assert.Contains(drops, row => MobDrops.Line(row).Length > 0);
    }

    [Fact]
    public void OnMap_sorts_high_level_first()
    {
        var mobs = MobCatalog.OnMap(800020200);
        Assert.True(mobs.Count >= 2);
        for (var i = 1; i < mobs.Count; i++)
        {
            Assert.True(mobs[i - 1].Level >= mobs[i].Level);
        }
    }

    [Fact]
    public void Magatia_lab_names_resolve_and_filter_via_mobs_maps()
    {
        var map = MapCatalog.Match("Lab - Area A-1");
        Assert.NotNull(map);
        Assert.Equal(261020100, map.Value.Id);

        var mobs = MobCatalog.OnMap(map.Value.Id);
        Assert.Contains(mobs, row => row.Name.Contains("Mutae", StringComparison.OrdinalIgnoreCase));
        Assert.All(mobs, row => Assert.Contains(map.Value.Id, row.Maps));
    }

    [Fact]
    public void Art_uri_points_at_gms62_stand_render()
    {
        Assert.Equal(
            "https://maplestory.io/api/GMS/62/mob/1210102/render/stand",
            MobCatalog.ArtUri(1210102).AbsoluteUri);
    }

    [Fact]
    public void Item_icon_uri_points_at_gms62_item_icon()
    {
        Assert.Equal(
            "https://maplestory.io/api/GMS/62/item/2000005/icon",
            MobCatalog.ItemIconUri(2000005)!.AbsoluteUri);
        Assert.Null(MobCatalog.ItemIconUri(0));
    }

    [Fact]
    public void Item_notes_options_do_not_include_monster_sections()
    {
        Assert.DoesNotContain(HoverSections.Options, option => option.Id is "mob-stats" or "mob-drops");
        var ui = new InGameUi();
        Assert.True(ui.IsEnabled("gear-rolls"));
        Assert.True(ui.IsEnabled("price-trend"));
        Assert.True(ui.IsEnabled("active-shops"));
    }

    [Fact]
    public void Unknown_rate_drops_still_format()
    {
        Assert.Equal("?", MobDrops.ChanceText(new MobDropRow("X", 1, 1, 0, true, false)));
    }

    [Fact]
    public void Catalog_elem_and_undead_become_trait_lines()
    {
        var ghost = Assert.Single(MobCatalog.All(), mob => mob.Name == "Nightghost");
        Assert.Equal("H3F3I3", ghost.Elem);
        Assert.True(ghost.Undead);
        var traits = MobTraits.Lines(ghost);
        Assert.Contains("Undead", traits);
        Assert.Contains(traits, line => line.Contains("Holy", StringComparison.Ordinal));
        Assert.Contains(traits, line => line.StartsWith("Weak to", StringComparison.Ordinal));
    }

    [Fact]
    public void Drop_family_order_is_meso_elixir_ore_scroll_maple_book_rest()
    {
        var rows = new[]
        {
            new MobDropRow("Blue Snail Shell", 1, 1, 100, false, false, 4000000, "etc"),
            new MobDropRow("[Mastery Book] Rush", 1, 1, 10, false, false, 2290004, "other"),
            new MobDropRow("Maple Sword", 1, 1, 5, false, false, 1302020, "equip"),
            new MobDropRow("Scroll for Helmet for DEF 10%", 1, 1, 20, false, false, 2040003, "scroll", 10),
            new MobDropRow("Scroll for Helmet for DEF 70%", 1, 1, 20, false, false, 2040001, "scroll", 70),
            new MobDropRow("Scroll for Helmet for DEF 60%", 1, 1, 20, false, false, 2040002, "scroll", 60),
            new MobDropRow("Scroll for Helmet for DEF 30%", 1, 1, 20, false, false, 2040019, "scroll", 30),
            new MobDropRow("The Summoning Rock", 1, 1, 30, false, false, 4006001, "etc"),
            new MobDropRow("Bronze Ore", 1, 1, 40, false, false, 4010000, "etc"),
            new MobDropRow("Power Elixir", 1, 1, 50, false, false, 2000005, "use"),
            new MobDropRow("Meso", 10, 20, 500000, false, true),
        };

        var ordered = MobDrops.Ordered(rows).Select(row => row.Name).ToList();
        Assert.Equal(
            [
                "Meso",
                "Power Elixir",
                "Bronze Ore",
                "The Summoning Rock",
                "Scroll for Helmet for DEF 30%",
                "Scroll for Helmet for DEF 60%",
                "Scroll for Helmet for DEF 70%",
                "Scroll for Helmet for DEF 10%",
                "Maple Sword",
                "[Mastery Book] Rush",
                "Blue Snail Shell",
            ],
            ordered);
    }
}
