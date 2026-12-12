using System.Text.Json;
using System.Text.Json.Serialization;
using SE2Core;

namespace SE2BatteryMonitor;

internal sealed class BatteryMonitorSettings
{
    private const double DefaultScanIntervalSeconds = 1.0;
    private const double MinimumScanIntervalSeconds = 0.1;
    private const double MaximumScanIntervalSeconds = 60.0;
    private readonly string _path;
    private DateTime _lastWriteTimeUtc;
    private double _scanIntervalSeconds = DefaultScanIntervalSeconds;

    public BatteryMonitorSettings(string pluginDirectory)
    {
        _path = Path.Combine(pluginDirectory, "battery-monitor.json");
    }

    public TimeSpan ScanInterval => TimeSpan.FromSeconds(_scanIntervalSeconds);

    public void ReloadIfChanged()
    {
        try
        {
            if (!File.Exists(_path))
                CreateDefaultFile();

            var lastWriteTimeUtc = File.GetLastWriteTimeUtc(_path);
            if (lastWriteTimeUtc == _lastWriteTimeUtc)
                return;

            var json = File.ReadAllText(_path);
            _lastWriteTimeUtc = lastWriteTimeUtc;
            var configuration = JsonSerializer.Deserialize<Configuration>(json);
            if (configuration is null)
                throw new InvalidDataException("The configuration file was empty.");

            if (!double.IsFinite(configuration.ScanIntervalSeconds)
                || configuration.ScanIntervalSeconds < MinimumScanIntervalSeconds
                || configuration.ScanIntervalSeconds > MaximumScanIntervalSeconds)
            {
                Log.Write($"Invalid scanIntervalSeconds in {_path}; expected {MinimumScanIntervalSeconds}-{MaximumScanIntervalSeconds}. Keeping the previous value.");
                return;
            }

            if (_scanIntervalSeconds != configuration.ScanIntervalSeconds)
            {
                _scanIntervalSeconds = configuration.ScanIntervalSeconds;
                Log.Write($"Scan interval set to {_scanIntervalSeconds:0.##} seconds.");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Could not load settings from {_path}: {ex.Message}");
        }
    }

    private void CreateDefaultFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        try
        {
            using var stream = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(stream, new Configuration());
        }
        catch (IOException) when (File.Exists(_path))
        {
        }
    }

    private sealed class Configuration
    {
        [JsonPropertyName("scanIntervalSeconds")]
        public double ScanIntervalSeconds { get; set; } = DefaultScanIntervalSeconds;
    }
}
