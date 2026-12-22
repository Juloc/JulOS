using Base.Ui;
using JulOS.Desktop;
using Xunit;

namespace JulOS.Tests.Desktop;

/// <summary>A window of JulOS's own pages that comes back with the page shows the picture of the tile its path belongs to.</summary>
public class DeskPlacesPictureTests
{
    private static readonly AppEntry Own = new("julos", "JulOS", "/icon.svg", "/", Symbol: "home");
    private static readonly AppEntry[] Tiles = [new("settings", "Settings", "/icon.svg", "/settings", Symbol: "sliders", ImageHref: "/a.svg"), new("hosts", "Machines", "/icon.svg", "/hosts", Symbol: "monitor", ImageHref: "/b.svg"), new("x", "App", "/icon.svg", "https://app.example.com/")];

    [Theory]
    [InlineData("/settings", "/a.svg")]
    [InlineData("/settings/look?x=1", "/a.svg")]
    [InlineData("/hosts/7#log", "/b.svg")]
    [InlineData("/settingsx", null)]
    [InlineData("/", null)]
    public void The_picture_is_the_one_of_the_tile(string path, string? picture)
    {
        var entry = JulOS.Desktop.DeskPlaces.PictureOf(Own, Tiles, path);
        Assert.Equal(picture, entry.ImageHref);
        Assert.Equal("julos", entry.Id);
    }
}
