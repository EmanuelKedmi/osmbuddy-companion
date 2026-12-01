using MarketNotes.Companion.Launch;
using Xunit;

namespace MarketNotes.Companion.Tests;

public class NgmLaunchTests
{
    private const string Ours = @"C:\Companion\MarketNotes.Companion.exe";
    private const string Ngm = @"C:\ProgramData\Nexon\NGM\NGM64.exe";

    [Fact]
    public void Launch_argument_is_only_an_ngm_scheme()
    {
        Assert.True(NgmLaunch.IsLaunchArgument("ngm://launch/world"));
        Assert.True(NgmLaunch.IsLaunchArgument("  NGM:launch"));
        Assert.False(NgmLaunch.IsLaunchArgument(null));
        Assert.False(NgmLaunch.IsLaunchArgument(""));
        Assert.False(NgmLaunch.IsLaunchArgument("https://maplestoryworlds.nexon.com/ngm://launch"));
        Assert.False(NgmLaunch.IsLaunchArgument(new string('a', NgmLaunch.MaxArgumentLength + 1)));
    }

    [Fact]
    public void Command_parser_returns_the_executable_and_drops_the_rest()
    {
        Assert.Equal(Ngm, NgmLaunch.ExecutableFromCommand($"\"{Ngm}\" \"%1\""));
        Assert.Equal(Ngm, NgmLaunch.ExecutableFromCommand(Ngm + " %1"));
        Assert.Equal(Ours, NgmLaunch.ExecutableFromCommand($"\"{Ours}\" \"%1\""));
        Assert.Null(NgmLaunch.ExecutableFromCommand("   "));
        Assert.Null(NgmLaunch.ExecutableFromCommand("\"unterminated"));
    }

    [Fact]
    public void A_foreign_ngm_command_is_saved_and_replaced()
    {
        var plan = NgmLaunch.Decide($"\"{Ngm}\" \"%1\"", null, null, Ours);
        Assert.Equal(Ngm, plan.LauncherPath);
        Assert.True(plan.RewriteHandler);
    }

    [Fact]
    public void Our_command_keeps_the_saved_launcher()
    {
        var plan = NgmLaunch.Decide($"\"{Ours}\" \"%1\"", null, Ngm, Ours);
        Assert.Equal(Ngm, plan.LauncherPath);
        Assert.False(plan.RewriteHandler);
    }

    [Fact]
    public void Ngm_taking_the_scheme_back_is_wrapped_again()
    {
        var plan = NgmLaunch.Decide($"\"{Ngm}\" \"%1\"", null, @"C:\old\NGM64.exe", Ours);
        Assert.Equal(Ngm, plan.LauncherPath);
        Assert.True(plan.RewriteHandler);
    }

    [Fact]
    public void Machine_command_is_used_when_the_user_key_is_empty()
    {
        var plan = NgmLaunch.Decide(null, $"\"{Ngm}\" \"%1\"", null, Ours);
        Assert.Equal(Ngm, plan.LauncherPath);
        Assert.True(plan.RewriteHandler);
    }

    [Fact]
    public void A_command_that_is_not_ngm_is_not_the_launcher()
    {
        var plan = NgmLaunch.Decide(
            @"C:\Games\MapleStory.exe %1",
            $"\"{Ngm}\" \"%1\"",
            null,
            Ours);
        Assert.Equal(Ngm, plan.LauncherPath);
        Assert.True(plan.RewriteHandler);
    }

    [Fact]
    public void Hijack_preference_is_off_until_it_is_turned_on()
    {
        var path = Path.Combine(Path.GetTempPath(), "ngm-hijack-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            Assert.False(NgmHijackPreference.IsEnabled(path));
            Assert.True(NgmHijackPreference.SetEnabled(true, path));
            Assert.True(NgmHijackPreference.IsEnabled(path));
            Assert.True(NgmHijackPreference.SetEnabled(false, path));
            Assert.False(NgmHijackPreference.IsEnabled(path));
            File.WriteAllText(path, "yes");
            Assert.False(NgmHijackPreference.IsEnabled(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Inspect_keeps_the_game_and_drops_the_login()
    {
        const string token = "12345678:super-secret-token";
        const string session = "session-secret-a2sk";
        var raw = "-dll:platform.nexon.com/NGM/Bin/NGMDll.dll:1 -locale:KR -mode:launch -game:'106603@1585' -token:'"
            + token + "' -passarg:'WebStart' -a2sk:'" + session
            + "' -position:'GameWeb|https://maplestoryworlds.nexon.com/en/play/ac4b74314918466b958744404215cef1/?ticket=nope'";
        var report = NgmLaunchInspect.Describe("ngm://launch/" + Uri.EscapeDataString(raw));

        Assert.NotNull(report);
        Assert.Equal("106603@1585", report.Game);
        Assert.Equal("12345678", report.MemberId);
        Assert.DoesNotContain("super-secret-token", report.Text);
        Assert.DoesNotContain(session, report.Text);
        Assert.DoesNotContain("nope", report.Text);
        Assert.Contains("flags: dll, locale, mode, game, token, passarg, a2sk, position", report.Text);
        Assert.Contains("locale: KR", report.Text);
        Assert.Contains("passarg: WebStart", report.Text);
        Assert.Contains("shape numeric-id-then-separator, memberId 12345678", report.Text);
        Assert.Contains("a2sk: present, length " + session.Length + ", shape opaque", report.Text);
        Assert.Contains("ac4b74314918466b958744404215cef1", report.Text);
    }

    [Fact]
    public void Inspect_describes_a_worlds_handoff_without_its_secrets()
    {
        const string insign = "12345678:insign-secret-value-padding-padding-padding-padding-padding-xx";
        const string pass = "blob-ac4b74314918466b958744404215cef1-secret-passarg-value-that-is-long-enough-to-hide";
        var raw = "-mode:launch -game:'106603@1585' -passarg:'" + pass + "' -insign_token:'" + insign
            + "' -position:'GameWeb|https://maplestoryworlds.nexon.com/en/play/ac4b74314918466b958744404215cef1/'";
        var report = NgmLaunchInspect.Describe("ngm://launch/" + raw);

        Assert.NotNull(report);
        Assert.Equal("12345678", report.MemberId);
        Assert.DoesNotContain("insign-secret", report.Text);
        Assert.DoesNotContain("secret-passarg", report.Text);
        Assert.Contains("insign_token: present, length " + insign.Length + ", shape numeric-id-then-separator, memberId 12345678", report.Text);
        Assert.Contains("passarg: present, length " + pass.Length + ", shape opaque, embeds the world id", report.Text);
    }

    [Fact]
    public void Inspect_leaves_an_opaque_token_unnamed()
    {
        var report = NgmLaunchInspect.Describe("ngm://launch/ -mode:launch -game:106498:0 -token:'not-a-member'");

        Assert.NotNull(report);
        Assert.Equal("106498:0", report.Game);
        Assert.Null(report.MemberId);
        Assert.DoesNotContain("not-a-member", report.Text);
        Assert.Contains("token: present, length 12, shape opaque", report.Text);
    }

    [Fact]
    public void Osm_launch_is_worlds_plus_the_old_school_world()
    {
        var osm = "ngm://launch/ -mode:launch -game:'106603@1585' -position:'GameWeb|https://maplestoryworlds.nexon.com/en/play/"
            + NgmLaunchInspect.OsmWorldId + "/'";
        var otherWorld = "ngm://launch/ -mode:launch -game:'106603@1585' -position:'GameWeb|https://maplestoryworlds.nexon.com/en/play/ffffffffffffffffffffffffffffffff/'";
        var maple = "ngm://launch/ -game:589825:0 -position:'GameWeb|https://maplestory.nexon.com/'";
        var fromPassarg = "ngm://launch/ -game:106603@1585 -passarg:'prefix-" + NgmLaunchInspect.OsmWorldId + "-suffix'";

        Assert.True(NgmLaunchInspect.IsOsmLaunch(osm));
        Assert.True(NgmLaunchInspect.IsOsmLaunch(fromPassarg));
        Assert.False(NgmLaunchInspect.IsOsmLaunch(otherWorld));
        Assert.False(NgmLaunchInspect.IsOsmLaunch(maple));
        Assert.False(NgmLaunchInspect.IsOsmLaunch(null));
    }

    [Fact]
    public void Inspect_ignores_a_string_that_is_not_a_launch()
    {
        Assert.Null(NgmLaunchInspect.Describe("https://maplestoryworlds.nexon.com/ngm://launch/"));
    }

    [Fact]
    public void Nothing_to_forward_to_leaves_the_handler_alone()
    {
        var plan = NgmLaunch.Decide(null, null, null, Ours);
        Assert.Null(plan.LauncherPath);
        Assert.False(plan.RewriteHandler);
    }
}
