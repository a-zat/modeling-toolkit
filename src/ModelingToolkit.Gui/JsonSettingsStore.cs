using System.Text.Json;
using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui;

/// <summary>
/// The settings in <c>settings.json</c>, in the folder of the application data of the user (on macOS
/// <c>~/Library/Application Support/ModelingToolkit</c>), written once they stop changing, as a slider dragged changes
/// them many times, and read again when the file is edited. A file that cannot be read leaves the settings as they were.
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
    private readonly Lock _lock = new();
    private readonly Timer _writer;
    private bool _pending; // settings saved and not yet written

    /// <summary>How long the settings must stay as they are before they are written.</summary>
    public static TimeSpan WriteDelay { get; } = TimeSpan.FromMilliseconds(300);

    public JsonSettingsStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ModelingToolkit", "settings.json"))
    {
    }

    public JsonSettingsStore(string location)
    {
        Location = location;
        _writer = new Timer(_ => Flush());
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
        lock (_lock)
        {
            if (_pending)
            {
                return _last; // newer than the file, which they are about to replace
            }
        }
        try
        {
            if (File.Exists(Location))
            {
                // A file being written, or edited into something that is not settings, leaves them as they were.
                AppSettings read = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Location!), Options) ?? _last;
                lock (_lock)
                {
                    _last = read;
                }
                return read;
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return _last;
        }

        Write(_last); // there to be edited
        return _last;
    }

    /// <summary>Keeps the settings, and writes them once they stay as they are for <see cref="WriteDelay"/>.</summary>
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_lock)
        {
            _last = settings;
            _pending = true;
        }
        _writer.Change(WriteDelay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Writes the settings kept and not yet written, at once.</summary>
    public void Flush()
    {
        AppSettings settings;
        lock (_lock)
        {
            if (!_pending)
            {
                return;
            }
            _pending = false;
            settings = _last;
        }
        Write(settings);
    }

    // Beside the file, then put in its place, so that it is never read half written.
    private void Write(AppSettings settings)
    {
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

    public void Dispose()
    {
        _writer.Dispose();
        Flush();
        _watcher?.Dispose();
    }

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
