using System.IO;
using PressPlay.Common;
using PressPlay.Models;
using PressPlay.Serialization;

namespace PressPlay.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Settings_come_back_as_they_were()
    {
        var file = _folder["settings.json"];
        var settings = new AppSettings { StillSeconds = 7, Reporter = "Ana Ruiz", KeptVersions = 3, OutlineClock = true, LastDeliveries = { "web", "tv-xdcam" }, OutlineColumns = { ["Notes"] = 0 } };
        settings.Brand.LogoPath = @"C:\logos\Canal Ñ.svg";
        settings.Save(file);
        var back = AppSettings.Load(file);
        Assert.Equal((7, "Ana Ruiz", 3, true, @"C:\logos\Canal Ñ.svg"), (back.StillSeconds, back.Reporter, back.KeptVersions, back.OutlineClock, back.Brand.LogoPath));
        Assert.Equal(new[] { "web", "tv-xdcam" }, back.LastDeliveries);
        Assert.Equal(0, back.OutlineColumns["Notes"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[1, 2]")]
    public void A_damaged_file_gives_the_usual_settings(string text)
    {
        var file = _folder["settings.json"];
        File.WriteAllText(file, text);
        Assert.Equal(new AppSettings().StillSeconds, AppSettings.Load(file).StillSeconds);
    }

    [Fact]
    public void Impossible_values_are_put_right()
    {
        var file = _folder["settings.json"];
        File.WriteAllText(file, """{ "stillSeconds": -4, "StillSeconds": -4, "DefaultWidth": 0, "WordsPerMinute": 100000, "KeptVersions": -1, "Brand": null, "LastDeliveries": null, "Unknown": { "a": 1 } }""");
        var settings = AppSettings.Load(file);
        Assert.Equal((0.2, 16, 320, 0), (settings.StillSeconds, settings.DefaultWidth, settings.WordsPerMinute, settings.KeptVersions));
        Assert.NotNull(settings.Brand);
        Assert.NotNull(settings.LastDeliveries);
    }

    [Fact]
    public void Tests_never_touch_the_profile_of_whoever_runs_them()
    {
        Assert.StartsWith(Path.GetTempPath(), AppPaths.Roaming, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetTempPath(), AppPaths.ProxyCache, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Recordings_go_next_to_the_project()
    {
        var project = _folder["Market.ppproj"];
        Assert.Equal(_folder["Market - Recordings"], AppPaths.RecordingsFor(project, create: false));
        Assert.False(Directory.Exists(_folder["Market - Recordings"]));
        Assert.True(Directory.Exists(AppPaths.RecordingsFor(project)));
    }

    [Fact]
    public void Recent_projects_are_kept_in_order_and_only_once()
    {
        var file = _folder["recent.json"];
        Assert.Empty(RecentProjects.Load(file));
        for (int i = 0; i < 20; i++)
            RecentProjects.Add($@"C:\p\{i}.ppproj", $"P{i}", file);
        RecentProjects.Add(@"c:\P\10.ppproj", "Ten", file);
        var list = RecentProjects.Load(file);
        Assert.Equal(16, list.Count);
        Assert.Equal(("Ten", "P19", "P18"), (list[0].Name, list[1].Name, list[2].Name));
        Assert.Single(list, p => p.FilePath.EndsWith("10.ppproj"));
        RecentProjects.Remove(@"C:\p\19.ppproj", file);
        Assert.Equal("P18", RecentProjects.Load(file)[1].Name);
    }

    // ── Autosave ────────────────────────────────────────────────────────────

    [Fact]
    public void Work_that_was_not_saved_can_be_recovered()
    {
        var store = new AutosaveStore(_folder["auto"]);
        Assert.Empty(store.FindRecoverable());
        var project = Project.CreateDefault();
        project.Name = "Market";
        store.WriteRecovery(project.Id, project.Name, @"C:\p\market.ppproj", ProjectSerializer.Serialize(project));
        store.WriteRecovery("other", "Other", null, ProjectSerializer.Serialize(new Project()));
        File.WriteAllText(_folder["auto/broken.json"], "{");
        File.WriteAllText(_folder["auto/orphan.json"], "{}");

        var found = store.FindRecoverable();
        Assert.Equal(new[] { "Market", "Other" }, found.Select(r => r.Name).Order());
        var market = found.Single(r => r.Name == "Market");
        Assert.Equal(@"C:\p\market.ppproj", market.OriginalPath);
        Assert.Equal(project.Id, ProjectSerializer.Load(market.File).Project.Id);

        store.ClearRecovery(project.Id);
        Assert.Equal("Other", Assert.Single(store.FindRecoverable()).Name);
    }

    [Fact]
    public void Only_the_last_versions_are_kept()
    {
        var store = new AutosaveStore(_folder["auto"]);
        var versions = Directory.CreateDirectory(_folder["auto/Versions/id"]).FullName;
        for (int day = 1; day <= 5; day++)
            File.WriteAllText(Path.Combine(versions, $"2026010{day}-120000{ProjectSerializer.Extension}"), "x");
        File.WriteAllText(Path.Combine(versions, "notes" + ProjectSerializer.Extension), "x");
        store.AddVersion("id", new byte[] { 1, 2, 3 }, 3);
        var kept = store.Versions("id");
        Assert.Equal(3, kept.Count);
        Assert.Equal(3, kept[0].Size);
        Assert.Equal(new[] { new DateTime(2026, 1, 5, 12, 0, 0), new DateTime(2026, 1, 4, 12, 0, 0) }, kept.Skip(1).Select(v => v.SavedAt));
        store.AddVersion("none", new byte[] { 1 }, 0);
        Assert.Empty(store.Versions("none"));
    }
}
