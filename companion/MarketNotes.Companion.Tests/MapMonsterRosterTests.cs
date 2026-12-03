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
}
