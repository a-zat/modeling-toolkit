using System.Text.Json;
using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui;

/// <summary>
/// The settings in <c>settings.json</c>, in the folder of the application data of the user (on macOS
/// <c>~/Library/Application Support/ModelingToolkit</c>), written when they change and read again when the file is
/// edited. A file that cannot be read leaves the settings as they were.
/// </summary>
internal sealed class JsonSettingsStore : ISettingsStore, IDisposable
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly FileSystemWatcher? _watcher;
    private string? _written; // the text last written, whose change notifications are our own
    private AppSettings _last = new(); // the settings last read or written

    public JsonSettingsStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ModelingToolkit", "settings.json"))
    {
    }

    public JsonSettingsStore(string location)
    {
        Location = location;
        string folder = Path.GetDirectoryName(location)!;
        try
        {
            Directory.CreateDirectory(folder);
            _watcher = new FileSystemWatcher(folder, Path.GetFileName(location))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            };
            _watcher.Changed += OnFileChanged;
            _watcher.Created += OnFileChanged;
            _watcher.Renamed += OnFileChanged;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or PlatformNotSupportedException)
        {
            _watcher = null; // the settings still work, without following the file
        }
    }

    public string? Location { get; }

    public event EventHandler? Changed;

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(Location))
            {
                // A file being written, or edited into something that is not settings, leaves them as they were.
                _last = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Location!), Options) ?? _last;
                return _last;
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return _last;
        }

        Save(_last); // there to be edited
        return _last;
    }

    /// <summary>Writes the settings beside the file, then puts them in its place, so that it is never read half written.</summary>
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _last = settings;
        string text = JsonSerializer.Serialize(settings, Options);
        string temporary = Location + ".writing";
        try
        {
            if (File.Exists(Location) && File.ReadAllText(Location!) == text)
            {
                return;
            }
            _written = text;
            File.WriteAllText(temporary, text);
            File.Move(temporary, Location!, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Kept for this session only.
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public void Dispose() => _watcher?.Dispose();

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        try
        {
            if (File.ReadAllText(Location!) == _written)
            {
                return;
            }
        }
        catch (IOException)
        {
            return; // still being written: another notification follows
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
