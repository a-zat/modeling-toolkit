using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mtk-settings-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Settings_written_are_read_again()
    {
        string path = Path.Combine(_folder, "settings.json");
        using (var store = new JsonSettingsStore(path))
        {
            store.Save(new AppSettings { DarkTheme = true, EdgeWidth = 2 });
        }

        using var again = new JsonSettingsStore(path);
        AppSettings read = again.Load();

        Assert.True(read.DarkTheme);
        Assert.Equal(2, read.EdgeWidth);
        Assert.False(File.Exists(path + ".writing"));
    }

    [Fact]
    public void A_file_that_cannot_be_read_leaves_the_settings_as_they_were()
    {
        string path = Path.Combine(_folder, "settings.json");
        using var store = new JsonSettingsStore(path);
        store.Save(new AppSettings { DarkTheme = true });

        File.WriteAllText(path, "{ \"darkTheme\": tr"); // as while another program writes it

        Assert.True(store.Load().DarkTheme);
    }

    [Fact]
    public void Settings_changed_one_after_the_other_are_written_once_they_stop_changing()
    {
        string path = Path.Combine(_folder, "settings.json");
        using var store = new JsonSettingsStore(path);
        store.Load(); // writes the defaults, there to be edited
        DateTime written = File.GetLastWriteTimeUtc(path);
        string before = File.ReadAllText(path);

        for (int width = 1; width <= 5; width++)
        {
            store.Save(new AppSettings { EdgeWidth = width });
        }

        Assert.Equal(before, File.ReadAllText(path)); // not yet
        Assert.Equal(5, store.Load().EdgeWidth); // the settings kept, newer than the file
        store.Flush();
        Assert.Contains("\"edgeWidth\": 5", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.True(File.GetLastWriteTimeUtc(path) >= written);
    }
}
