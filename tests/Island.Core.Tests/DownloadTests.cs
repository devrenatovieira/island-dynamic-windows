// SPDX-License-Identifier: GPL-3.0-or-later

using Island.Core;

namespace Island.Core.Tests;

[Collection("language")]
public class DownloadTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("video.mp4.crdownload", true)]
    [InlineData("Unconfirmed 12345.crdownload", true)]
    [InlineData("setup.exe.part", true)]
    [InlineData("ISO.iso.PARTIAL", true)]
    [InlineData("abc.tmp", true)]
    [InlineData(".part", false)]
    [InlineData("report.pdf", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Recognises_temporary_files(string? name, bool want) => Assert.Equal(want, DownloadNames.IsPartial(name));

    [Theory]
    [InlineData("video.mp4.crdownload", "video.mp4")]
    [InlineData("setup.exe.part", "setup.exe")]
    [InlineData("Unconfirmed 12345.crdownload", null)]
    [InlineData("a1b2c3.tmp", null)]
    [InlineData("report.pdf", null)]
    public void Final_name_when_the_browser_chose_it(string partial, string? want) => Assert.Equal(want, DownloadNames.FinalName(partial));

    [Theory]
    [InlineData("video.mp4.crdownload", "video.mp4", "video.mp4")]
    [InlineData("setup.exe.part", "setup.exe", "setup.exe")]
    [InlineData("Unconfirmed 1.crdownload", "x.zip.crdownload", null)]
    [InlineData("doc.docx", "doc2.docx", null)]
    [InlineData("x.tmp", "~$doc.docx", null)]
    [InlineData("x.part", ".hidden", null)]
    public void A_rename_out_of_a_temporary_name_finishes(string from, string to, string? want) => Assert.Equal(want, DownloadNames.Finished(from, to));

    [Fact]
    public void Speed_comes_from_growth_and_the_first_reading_is_a_baseline()
    {
        var d = new DownloadProgress(@"C:\D\a.zip.crdownload", null, T0);
        d.Sample(50_000_000, T0.AddSeconds(1)); // already had 50 MB when we looked
        Assert.Equal(0, d.BytesPerSecond);
        d.Sample(51_000_000, T0.AddSeconds(2));
        Assert.Equal(1_000_000, d.BytesPerSecond);
        d.Sample(53_000_000, T0.AddSeconds(3));
        Assert.InRange(d.BytesPerSecond, 1_000_001, 1_999_999); // smoothed toward 2 MB/s
        Assert.Equal(53_000_000, d.Bytes);
        Assert.Equal("a.zip", d.Name);
    }

    [Fact]
    public void A_download_that_stops_growing_stalls()
    {
        var d = new DownloadProgress("a.part", 10, T0);
        d.Sample(20, T0.AddSeconds(5));
        Assert.False(d.Stalled(T0.AddSeconds(60), TimeSpan.FromSeconds(90)));
        d.Sample(20, T0.AddSeconds(80));
        Assert.True(d.Stalled(T0.AddSeconds(95), TimeSpan.FromSeconds(90)));
    }

    [Fact]
    public void Tracker_follows_chrome_from_unconfirmed_to_done()
    {
        var t = new DownloadTracker();
        Assert.True(t.Seen(@"C:\D\Unconfirmed 7.crdownload", null, T0));
        Assert.False(t.Seen(@"C:\D\Unconfirmed 7.crdownload", 100, T0.AddSeconds(1)));
        Assert.False(t.Seen(@"C:\D\notes.txt", 5, T0)); // not a download
        Assert.Null(t.Renamed(@"C:\D\Unconfirmed 7.crdownload", @"C:\D\movie.mkv.crdownload"));
        Assert.Equal("movie.mkv", Assert.Single(t.Active).Name);
        Assert.Equal("movie.mkv", t.Renamed(@"C:\D\movie.mkv.crdownload", @"C:\D\movie.mkv"));
        Assert.Equal(0, t.Count);
    }

    [Fact]
    public void Tracker_drops_cancelled_and_stalled_downloads()
    {
        var t = new DownloadTracker();
        t.Seen("a.part", 1, T0);
        t.Seen("b.part", 1, T0);
        Assert.True(t.Gone("a.part"));
        Assert.False(t.Gone("a.part"));
        Assert.Equal(1, t.Prune(T0.AddMinutes(5), TimeSpan.FromSeconds(90)));
        Assert.Equal(0, t.Count);
    }

    [Fact]
    public void Bytes_read_well()
    {
        L.Use(LanguageChoice.Portuguese);
        Assert.Equal("820 B", Format.Bytes(820));
        Assert.Equal("1,5 KB", Format.Bytes(1536));
        Assert.Equal("12,3 MB", Format.Bytes((long)(12.3 * 1024 * 1024)));
        Assert.Equal("150 MB", Format.Bytes(150L * 1024 * 1024));
        L.Use(LanguageChoice.English);
        Assert.Equal("2.0 GB", Format.Bytes(2L * 1024 * 1024 * 1024));
        L.Use(LanguageChoice.Portuguese);
    }
}
