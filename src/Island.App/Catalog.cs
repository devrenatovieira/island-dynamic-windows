// SPDX-License-Identifier: GPL-3.0-or-later
// Every tab and service of the island, in one place.

using Island.App.Tabs;

namespace Island.App;

static class Catalog
{
    public static IReadOnlyList<IslandTab> Tabs() =>
    [
        new HomeTab(),
    ];

    public static IReadOnlyList<IIslandService> Services() =>
    [
    ];
}

/// <summary>A tab that talks to the island (opens other tabs, reads services).</summary>
interface IHostedTab
{
    void Attach(IIslandHost host);
}
