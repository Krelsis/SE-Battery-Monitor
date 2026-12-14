// SE2Core - shared prototype core, vendored from the prototype-engineers skill (core\).
// This branch adapts session discovery to the Playtest GameCoreScene API.
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace SE2Core;

/// <summary>
/// Finds client and authoritative server world sessions from the core-scene entities.
/// Call <see cref="Refresh"/> on the engine thread.
/// </summary>
internal static class Sessions
{
    public static Session? Client { get; private set; }
    public static Session? Server { get; private set; }
    private static bool _loggedAmbiguousServerCandidate;

    public static void Refresh()
    {
        Session? server = null, client = null;
        Session? markedServer = null;
        Session? namedServer = null;
        Session? unmarkedServerCandidate = null;
        Session? existingServerCandidate = null;
        var namedServerCandidateCount = 0;
        var unmarkedServerCandidateCount = 0;
        var worldSessionCount = 0;
        var clientSessionCount = 0;
        var hostSessionCount = 0;
        var dedicatedServerSessionCount = 0;
        var missingOwnedSessionCount = 0;
        var unloadingSessionCount = 0;
        Entity? engine = Singleton<VRageCore>.Instance.Engine;
        object? sceneUserObject = engine?.Scene?.UserObject;
        var coreScene = sceneUserObject as GameCoreScene;
        if (coreScene is not null)
        {
            foreach (Entity entity in coreScene.Entities)
            {
                var worldSession = entity.TryGet<WorldSessionComponent>();
                if (worldSession is null)
                    continue;
                worldSessionCount++;

                Session? session = worldSession.OwnedSession;
                if (session is null)
                {
                    missingOwnedSessionCount++;
                    continue;
                }
                if (session.IsUnloading)
                {
                    unloadingSessionCount++;
                    continue;
                }

                string? sceneName = worldSession.Scene?.DebugName;
                var isClient = entity.TryGet<GameSessionClientComponent>() is not null
                    || string.Equals(sceneName, "Client", StringComparison.OrdinalIgnoreCase);
                if (isClient)
                {
                    client = session;
                    clientSessionCount++;
                }

                var isHost = entity.TryGet<GameSessionHostComponent>() is not null;
                var isDedicatedServer = entity.TryGet<GameSessionDedicatedServerComponent>() is not null;
                if (isHost)
                    hostSessionCount++;
                if (isDedicatedServer)
                    dedicatedServerSessionCount++;

                if (isHost || isDedicatedServer)
                {
                    markedServer = session;
                }
                else if (string.Equals(sceneName, "Server", StringComparison.OrdinalIgnoreCase))
                {
                    namedServer = session;
                    namedServerCandidateCount++;
                }
                else if (!isClient)
                {
                    unmarkedServerCandidate = session;
                    unmarkedServerCandidateCount++;
                    if (ReferenceEquals(session, Server))
                        existingServerCandidate = session;
                }
            }

            if (markedServer is not null)
            {
                server = markedServer;
                _loggedAmbiguousServerCandidate = false;
            }
            else if (namedServerCandidateCount > 0)
            {
                // New save sessions are appended after the old scene while it unloads.
                server = namedServer;
                if (namedServerCandidateCount == 1)
                {
                    _loggedAmbiguousServerCandidate = false;
                }
                else if (!_loggedAmbiguousServerCandidate)
                {
                    Log.Write(
                        $"Multiple server-scene sessions ({namedServerCandidateCount}); "
                        + "selected the newest scene entry.");
                    _loggedAmbiguousServerCandidate = true;
                }
            }
            else if (unmarkedServerCandidateCount == 1)
            {
                server = unmarkedServerCandidate;
                _loggedAmbiguousServerCandidate = false;
            }
            else if (unmarkedServerCandidateCount > 1
                && existingServerCandidate is not null)
            {
                server = existingServerCandidate;
                if (!_loggedAmbiguousServerCandidate)
                {
                    Log.Write(
                        $"Multiple unmarked server-session candidates ({unmarkedServerCandidateCount}); "
                        + "retaining the previous valid server session.");
                }
                _loggedAmbiguousServerCandidate = true;
            }
            else
            {
                _loggedAmbiguousServerCandidate = false;
            }
        }

        if (!ReferenceEquals(client, Client))
            Log.Write(client != null ? "Client session attached." : "Client session gone.");
        if (!ReferenceEquals(server, Server))
        {
            Log.Write(server != null
                ? $"Server session attached. worldSessions={worldSessionCount}, clients={clientSessionCount}, "
                    + $"hosts={hostSessionCount}, dedicated={dedicatedServerSessionCount}, "
                    + $"serverScenes={namedServerCandidateCount}, unmarked={unmarkedServerCandidateCount}."
                : $"No server session. worldSessions={worldSessionCount}, clients={clientSessionCount}, "
                    + $"hosts={hostSessionCount}, dedicated={dedicatedServerSessionCount}, "
                    + $"missingOwned={missingOwnedSessionCount}, unloading={unloadingSessionCount}, "
                    + $"serverScenes={namedServerCandidateCount}, unmarked={unmarkedServerCandidateCount}, coreScene={coreScene is not null}, "
                    + $"scene={sceneUserObject?.GetType().FullName ?? "<null>"}.");
        }
        Client = client;
        Server = server;
    }
}
