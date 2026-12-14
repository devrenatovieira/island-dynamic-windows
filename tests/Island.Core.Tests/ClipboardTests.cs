// SPDX-License-Identifier: GPL-3.0-or-later

using Island.Core;

namespace Island.Core.Tests;

public class ClipboardTests
{
    [Fact]
    public void Push_puts_newest_first_moves_duplicates_and_trims()
    {
        var items = new List<ClipItem>();
        foreach (var s in new[] { "a", "b", "c" })
            items = ClipHistory.Push(items, ClipItem.FromText(s), max: 3);
        Assert.Equal(["c", "b", "a"], items.Select(i => i.Text));
        items = ClipHistory.Push(items, ClipItem.FromText("a"), max: 3);
        Assert.Equal(["a", "c", "b"], items.Select(i => i.Text));
        items = ClipHistory.Push(items, ClipItem.FromText("d"), max: 3);
        Assert.Equal(["d", "a", "c"], items.Select(i => i.Text));
    }

    [Fact]
    public void Push_does_not_change_the_old_list_and_keeps_at_least_one()
    {
        var old = new List<ClipItem> { ClipItem.FromText("x") };
        var next = ClipHistory.Push(old, ClipItem.FromText("y"), max: 0);
        Assert.Single(old);
        Assert.Equal("y", Assert.Single(next).Text);
    }

    [Fact]
    public void Same_image_bytes_are_one_item_and_kinds_do_not_collide()
    {
        var a = ClipItem.FromImage([1, 2, 3]);
        var b = ClipItem.FromImage([1, 2, 3]);
        var c = ClipItem.FromImage([1, 2, 4]);
        Assert.Equal(a.Key, b.Key);
        Assert.NotEqual(a.Key, c.Key);
        Assert.NotEqual(ClipItem.FromText("C:\\a").Key, ClipItem.FromFiles(["C:\\a"]).Key);
    }

    [Theory]
    [InlineData(new[] { "CF_UNICODETEXT" }, null, false)]
    [InlineData(new[] { "CF_UNICODETEXT", "CanIncludeInClipboardHistory" }, 1u, false)]
    [InlineData(new[] { "CF_UNICODETEXT", "CanIncludeInClipboardHistory" }, 0u, true)]
    [InlineData(new[] { "CF_UNICODETEXT", "ExcludeClipboardContentFromMonitorProcessing" }, null, true)]
    [InlineData(new[] { "Clipboard Viewer Ignore" }, null, true)]
    public void Secrets_flagged_by_password_managers_are_skipped(string[] formats, uint? canInclude, bool secret) =>
        Assert.Equal(secret, ClipHistory.IsSecret(formats, canInclude));

    [Fact]
    public void Keeps_only_text_that_is_not_blank_or_huge()
    {
        Assert.True(ClipHistory.Keep("oi"));
        Assert.False(ClipHistory.Keep("  \n\t"));
        Assert.False(ClipHistory.Keep(null));
        Assert.False(ClipHistory.Keep(new string('x', ClipHistory.MaxText + 1)));
    }

    [Fact]
    public void Preview_flattens_and_cuts()
    {
        Assert.Equal("a b c", ClipHistory.Preview("  a\n\n b\t c "));
        Assert.Equal("abc…", ClipHistory.Preview("abcdef", 3));
    }
}

[Collection("language")]
public class ClipboardDescribeTests
{
    [Fact]
    public void Describes_files_by_name()
    {
        L.Use(LanguageChoice.Portuguese);
        Assert.Equal("a.txt", ClipHistory.Describe(ClipItem.FromFiles([@"C:\x\a.txt"])));
        Assert.Equal("2 arquivos: a.txt, pasta", ClipHistory.Describe(ClipItem.FromFiles([@"C:\x\a.txt", @"C:\x\pasta\"])));
        Assert.Equal("Imagem", ClipHistory.Describe(ClipItem.FromImage([1])));
        L.Use(LanguageChoice.English);
        Assert.Equal("2 files: a.txt, pasta", ClipHistory.Describe(ClipItem.FromFiles([@"C:\x\a.txt", @"C:\x\pasta\"])));
        L.Use(LanguageChoice.Portuguese);
    }
}
