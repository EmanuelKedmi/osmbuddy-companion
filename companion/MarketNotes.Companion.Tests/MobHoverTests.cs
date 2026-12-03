using MarketNotes.Companion.Overlay;
using MarketNotes.Companion.Scanning;
using Xunit;

namespace MarketNotes.Companion.Tests;

public class MobHoverTests
{
    [Fact]
    public void Orange_mushroom_stats_and_drops_fill_the_monster_sections()
    {
        var ranked = MobCatalog.Rank("Orange Mushroom");
        var top = Assert.Single(ranked);
        Assert.Equal("Orange Mushroom", top.Mob.Name);
        Assert.Equal(100, top.Confidence);
        Assert.Equal(8, top.Mob.Level);
        Assert.Equal(80, top.Mob.Hp);

        var drops = MobDrops.For(top.Mob);
        Assert.NotEmpty(drops);
        Assert.Contains(drops, row => row.Meso || row.Name.Length > 0);

        var read = new HoverRead
        {
            ItemName = top.Mob.Name,
            Mob = top.Mob,
            MobCandidates = ranked,
            Drops = drops,
        };
        var card = HoverSections.Compose(read, id => id is "mob-stats" or "mob-drops", _ => false);
        Assert.NotNull(card);
        Assert.True(card.IsMonster);
        Assert.Equal(["mob-stats", "mob-drops"], card.Sections.Select(section => section.Id));
        var stats = Assert.Single(card.Sections, section => section.Id == "mob-stats");
        Assert.Contains(stats.Lines, line => line.Text == "Level 8");
        Assert.Contains(stats.Lines, line => line.Text.StartsWith("HP ", StringComparison.Ordinal));
        var dropSection = Assert.Single(card.Sections, section => section.Id == "mob-drops");
        Assert.NotEmpty(dropSection.Lines);
        Assert.DoesNotContain(card.Sections, section => section.Id == "price-trend");
    }

    [Fact]
    public void Partial_kentaurus_ocr_keeps_color_variants_for_the_switcher()
    {
        var ranked = MobCatalog.Rank("Kentaurus", mapId: 240020300);
        Assert.True(ranked.Count >= 2);
        Assert.Contains(ranked, row => row.Mob.Name == "Black Kentaurus");
        Assert.Contains(ranked, row => row.Mob.Name == "Blue Kentaurus");
        Assert.All(ranked, row => Assert.NotNull(row.Confidence));

        var read = new HoverRead
        {
            ItemName = ranked[0].Mob.Name,
            Mob = ranked[0].Mob,
            MobCandidates = ranked,
            SelectedMobIndex = 0,
            Drops = MobDrops.For(ranked[0].Mob),
        };
        var card = HoverSections.Compose(read, id => id == "mob-stats", _ => false)!;
        Assert.True(card.Matches.Count >= 2);
        Assert.Equal(0, card.SelectedMatch);
        Assert.Equal(ranked[0].Mob.Name, card.Matches[0].Name);
        Assert.NotNull(card.Matches[0].Confidence);

        var switchedRead = new HoverRead
        {
            ItemName = ranked[1].Mob.Name,
            Mob = ranked[1].Mob,
            MobCandidates = ranked,
            SelectedMobIndex = 1,
            Drops = MobDrops.For(ranked[1].Mob),
        };
        var switched = HoverSections.Compose(switchedRead, id => id is "mob-stats" or "mob-drops", _ => false)!;
        Assert.Equal(ranked[1].Mob.Name, switched.ItemName);
        Assert.Equal(1, switched.SelectedMatch);
    }

    [Fact]
    public void Exact_name_does_not_show_a_switcher_band()
    {
        var ranked = MobCatalog.Rank("Orange Mushroom");
        var read = new HoverRead
        {
            ItemName = "Orange Mushroom",
            Mob = ranked[0].Mob,
            MobCandidates = ranked,
            Drops = MobDrops.For(ranked[0].Mob),
        };
        var card = HoverSections.Compose(read, id => id == "mob-stats", _ => false)!;
        Assert.Single(card.Matches);
    }

    [Fact]
    public void Item_sections_stay_off_a_monster_card()
    {
        var mob = Assert.Single(MobCatalog.Rank("Mushmom")).Mob;
        var read = new HoverRead
        {
            ItemName = mob.Name,
            Mob = mob,
            MobCandidates = [new MobCandidate(mob, 100)],
            Drops = MobDrops.For(mob),
            Quote = new PriceQuote(null, "ignore"),
            Rolls = [new GearRoll("STR", 1, 2, 3)],
        };
        var card = HoverSections.Compose(read, _ => true, _ => false)!;
        Assert.DoesNotContain(card.Sections, section => section.Id is "gear-rolls" or "price-trend" or "active-shops");
        Assert.Contains(card.Sections, section => section.Id == "mob-stats");
    }

    [Fact]
    public void Monster_options_start_disabled()
    {
        var ui = new InGameUi();
        Assert.True(ui.IsEnabled("gear-rolls"));
        Assert.True(ui.ItemNotesEnabled);
        Assert.False(ui.IsEnabled("mob-stats"));
        Assert.False(ui.IsEnabled("mob-drops"));
        Assert.False(ui.MonsterNotesEnabled);
        ui.SetEnabled("mob-stats", true);
        Assert.True(ui.MonsterNotesEnabled);
        ui.SetEnabled("gear-rolls", false);
        ui.SetEnabled("price-trend", false);
        ui.SetEnabled("active-shops", false);
        Assert.False(ui.ItemNotesEnabled);
        Assert.True(ui.MonsterNotesEnabled);
    }

    [Fact]
    public void Pin_hides_only_when_unpinned()
    {
        Assert.True(HoverPin.ShouldHideOnMiss(pinned: false));
        Assert.False(HoverPin.ShouldHideOnMiss(pinned: true));
        Assert.True(HoverPin.ShouldReplace(pinned: false, "A", "B"));
        Assert.False(HoverPin.ShouldReplace(pinned: true, "A", "A"));
        Assert.True(HoverPin.ShouldReplace(pinned: true, "A", "B"));
    }

    [Fact]
    public void Drop_lines_mark_unknown_rates_and_meso()
    {
        var pap = Assert.Single(MobCatalog.Rank("Papulatus")).Mob;
        var drops = MobDrops.For(pap.Id);
        Assert.True(drops.Count > 40);
        Assert.Contains(drops, row => row.Meso);
        Assert.Contains(drops, row => MobDrops.Line(row).Contains('?', StringComparison.Ordinal) || !row.UnknownRate);
        Assert.Equal("?", MobDrops.ChanceText(new MobDropRow("X", 1, 1, 0, true, false)));
    }

    [Fact]
    public void Nameplate_filters_hp_noise()
    {
        var picks = MobNameplate.Candidates(["HP 80/80", "Orange Mushroom", "12/12"]).ToList();
        Assert.Equal(["Orange Mushroom"], picks);
        Assert.Equal("Orange Mushroom", MobNameplate.FromLines(["LV 8", "Orange Mushroom"]));
    }
}
