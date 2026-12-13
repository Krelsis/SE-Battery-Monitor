using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;
using SE2Core;
using System.Reflection;

namespace SE2BatteryMonitor;

/// <summary>
/// SE2 prototype: BatteryMonitor.
///
/// Scans server-side grids for electrical batteries, manages docked-grid charge modes, and updates tagged displays.
///
/// Layout (keeps game updates cheap - see the skill's "Surviving game updates"):
///   Game\      the ONLY code that touches the game: feature declarations + hooks (Game\Hooks.cs)
///              and reads/writes of game state. A game update means fixing this folder.
///   *.cs       the prototype's own logic, on plain data. No Keen.* namespaces except math.
///   SE2Core\   shared core, vendored from the skill (log, sessions, features, compat). Don't edit.
///
/// Load: SpaceEngineers2.exe "-plugins:C:\path\to\SE2BatteryMonitor.dll"
/// Log:  %APPDATA%\SpaceEngineers2\BatteryMonitor\BatteryMonitor*.log
/// </summary>
public class BatteryMonitorPlugin : IPlugin, IDisposable
{
    private static BatteryMonitorPlugin? _instance;
    private readonly Timer _timer;
    private readonly BatteryMonitorSettings _settings;
    private bool _installed;
    private int _tickQueued;
    private volatile bool _disposed;

    public BatteryMonitorPlugin(PluginHost host)
    {
        // Keep the constructor tiny. The game relaunches itself once at startup, so this runs in
        // a bootstrapper process too, long before the engine or Avalonia exist. Never patch,
        // bind ports or touch game/Avalonia types here.
        Log.Init("BatteryMonitor");
        Log.Write("Plugin loaded.");
        Log.Flush();
        Interlocked.Exchange(ref _instance, this);
        var pluginDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        _settings = new BatteryMonitorSettings(pluginDirectory);
        _timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    internal static void RequestImmediateScan() =>
        Volatile.Read(ref _instance)?.QueueTick();

    private void Pump()
    {
        try
        {
            _settings.ReloadIfChanged();

            // Only the process that brings up the engine gets past this check.
            if (!_disposed && VRageCore.HasValue)
            {
                if (!_installed)
                {
                    _installed = true;
                    // Declares every feature, checks all its game hooks/members exist, then patches
                    // only the features that are complete. Logs one ON/OFF line per feature.
                    try { Feature.InstallAll(new HarmonyLib.Harmony("se2.BatteryMonitor".ToLowerInvariant())); }
                    catch (Exception ex) { Log.Write($"Install failed: {ex}"); }
                }

                QueueTick();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Pump error: {ex}");
        }
        finally
        {
            if (!_disposed)
            {
                try { _timer.Change(_settings.ScanInterval, Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { }
            }
            Log.Flush();
        }
    }

    private void QueueTick()
    {
        if (_disposed || !VRageCore.HasValue || Interlocked.CompareExchange(ref _tickQueued, 1, 0) != 0)
            return;

        try
        {
            Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
            {
                Interlocked.Exchange(ref _tickQueued, 0);
                if (_disposed)
                    return;
                try { Sessions.Refresh(); }
                catch (Exception ex)
                {
                    Log.Write($"Session refresh failed: {ex}");
                    Log.Flush();
                    return;
                }

                try { global::SE2BatteryMonitor.Game.Hooks.Tick(); }
                catch (Exception ex) { Log.Write($"Battery scan failed: {ex}"); }
                finally { Log.Flush(); }
            });
        }
        catch
        {
            Interlocked.Exchange(ref _tickQueued, 0);
            throw;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Interlocked.CompareExchange(ref _instance, null, this);
        _timer.Dispose();
        Log.Close();
    }
}
