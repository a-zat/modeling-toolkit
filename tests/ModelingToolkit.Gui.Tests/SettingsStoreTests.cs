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
}
