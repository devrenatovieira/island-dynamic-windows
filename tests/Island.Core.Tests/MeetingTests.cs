// SPDX-License-Identifier: GPL-3.0-or-later

using Island.Core;

namespace Island.Core.Tests;

[Collection("language")]
public class MeetingTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(-3));

    static MeetingEvent At(string id, double startMin, double lengthMin = 30) =>
        new(id, id, Now.AddMinutes(startMin), Now.AddMinutes(startMin + lengthMin));

    [Theory]
    [InlineData("Entre: https://meet.google.com/abc-defg-hij.", "https://meet.google.com/abc-defg-hij")]
    [InlineData("<https://teams.microsoft.com/l/meetup-join/19%3ameeting_x/0?context=y>", "https://teams.microsoft.com/l/meetup-join/19%3ameeting_x/0?context=y")]
    [InlineData("Zoom: https://acme.zoom.us/j/123456789?pwd=abc)", "https://acme.zoom.us/j/123456789?pwd=abc")]
    [InlineData("https://meet.jit.si/Daily", "https://meet.jit.si/Daily")]
    [InlineData("sala 3, 2º andar", null)]
    public void Finds_the_video_call_link(string text, string? want) => Assert.Equal(want, Meetings.FindLink(null, "", text));

    [Fact]
    public void Picks_the_soonest_event_inside_the_lead_time()
    {
        var events = new[]
        {
            At("tarde", 120),
            At("daily", 5),
            At("antes", 3, 0) with { Start = Now.AddMinutes(3), End = Now.AddMinutes(3) },
            At("dia todo", -60, 24 * 60),
            At("começou", -0.5),
            At("já foi", -5),
        };
        Assert.Equal("começou", Meetings.Upcoming(events, Now, 10)?.Id);
        Assert.Equal("antes", Meetings.Upcoming(events.Where(e => e.Id != "começou"), Now, 10)?.Id);
        Assert.Null(Meetings.Upcoming([At("tarde", 120), At("dia todo", -60, 24 * 60)], Now, 10));
    }

    [Fact]
    public void Minutes_round_up_and_stop_at_zero()
    {
        Assert.Equal(5, Meetings.MinutesUntil(Now.AddMinutes(4.2), Now));
        Assert.Equal(1, Meetings.MinutesUntil(Now.AddSeconds(10), Now));
        Assert.Equal(0, Meetings.MinutesUntil(Now.AddSeconds(-30), Now));
    }

    [Fact]
    public void Text_reads_well()
    {
        L.Use(LanguageChoice.Portuguese);
        Assert.Equal("Daily em 5 min", Meetings.Text("Daily", 5));
        Assert.Equal("Daily agora", Meetings.Text(" Daily ", 0));
        Assert.Equal("Reunião agora", Meetings.Text("", 0));
        L.Use(LanguageChoice.English);
        Assert.Equal("Meeting in 2 min", Meetings.Text(null, 2));
        L.Use(LanguageChoice.Portuguese);
    }

    [Fact]
    public void Sleeps_until_the_next_event_enters_the_lead_time()
    {
        var tick = TimeSpan.FromSeconds(15);
        var max = TimeSpan.FromMinutes(15);
        Assert.Equal(tick, Meetings.NextWake([], Now, 10, showing: true, tick, max));
        Assert.Equal(max, Meetings.NextWake([At("tarde", 120)], Now, 10, false, tick, max));
        Assert.Equal(TimeSpan.FromMinutes(2), Meetings.NextWake([At("logo", 12), At("tarde", 120)], Now, 10, false, tick, max));
        Assert.Equal(TimeSpan.FromSeconds(1), Meetings.NextWake([At("já", 10.001)], Now, 10, false, tick, max));
    }

    [Theory]
    [InlineData("C:#Program Files#Zoom#bin#Zoom.exe", "Zoom")]
    [InlineData("C:#Program Files (x86)#Google#Chrome#Application#chrome.exe", "Chrome")]
    [InlineData("C:#Users#ana#AppData#Local#Discord#app-1.0.9#Discord.exe", "Discord")]
    [InlineData("MSTeams_8wekyb3d8bbwe", "Teams")]
    [InlineData("Microsoft.SkypeApp_kzf8qxf38zg5c", "Skype")]
    [InlineData("Contoso.RecorderPro_abc123", "RecorderPro")]
    [InlineData("C:#Tools#myrec.exe", "Myrec")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void App_names_from_consent_store_keys(string? key, string want) => Assert.Equal(want, CapabilityApps.DisplayName(key));

    [Fact]
    public void Store_apps_are_translated()
    {
        L.Use(LanguageChoice.English);
        Assert.Equal("Windows Camera", CapabilityApps.DisplayName("Microsoft.WindowsCamera_8wekyb3d8bbwe"));
        L.Use(LanguageChoice.Portuguese);
        Assert.Equal("Câmera do Windows", CapabilityApps.DisplayName("Microsoft.WindowsCamera_8wekyb3d8bbwe"));
    }

    [Fact]
    public void In_use_means_started_and_not_stopped()
    {
        Assert.True(CapabilityApps.InUse(133_800_000_000_000_000L, 0L));
        Assert.False(CapabilityApps.InUse(133_800_000_000_000_000L, 133_800_000_100_000_000L));
        Assert.False(CapabilityApps.InUse(null, null)); // never used
        Assert.False(CapabilityApps.InUse(0L, 0L));
        Assert.True(CapabilityApps.InUse(BitConverter.GetBytes(5L), BitConverter.GetBytes(0L)));
    }

    [Fact]
    public void Privacy_text_and_kinds()
    {
        L.Use(LanguageChoice.Portuguese);
        var none = PrivacyState.None;
        Assert.False(none.Any);
        Assert.Equal("", none.Text);
        Assert.Empty(none.Kinds);

        var call = new PrivacyState(["Zoom", "Chrome"], ["Zoom"]);
        Assert.True(call.Both);
        Assert.Equal("Zoom +1", call.Text);
        Assert.Equal([PrivacyKind.Microphone, PrivacyKind.Camera], call.Kinds);

        var cam = new PrivacyState([], ["Câmera do Windows"]);
        Assert.False(cam.Both);
        Assert.Equal("Câmera do Windows", cam.Text);
        Assert.Equal([PrivacyKind.Camera], cam.Kinds);

        Assert.True(call.SameAs(new PrivacyState(["Zoom", "Chrome"], ["Zoom"])));
        Assert.False(call.SameAs(cam));
        Assert.Equal(["Zoom", "Teams"], CapabilityApps.Distinct(["Zoom", "", "zoom", "Teams"]));
    }

    [Fact]
    public void Call_clock_survives_a_short_drop()
    {
        var c = default(CallClock).Next(true, Now);
        Assert.Equal(TimeSpan.FromMinutes(2), c.Elapsed(Now.AddMinutes(2)));
        c = c.Next(false, Now.AddMinutes(2));
        Assert.Null(c.Elapsed(Now.AddMinutes(2)));
        c = c.Next(true, Now.AddMinutes(2).AddSeconds(5)); // app reopened its stream
        Assert.Equal(Now, c.Start);
        c = c.Next(false, Now.AddMinutes(3)).Next(true, Now.AddMinutes(4)); // a new call
        Assert.Equal(Now.AddMinutes(4), c.Start);
        Assert.Equal(default, default(CallClock).Next(false, Now));
    }
}
