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

    public static void Refresh()
    {
        Session? server = null, client = null;
        Session? unmarkedServerCandidate = null;
        var unmarkedServerCandidateCount = 0;
        Entity? engine = Singleton<VRageCore>.Instance.Engine;
        if (engine?.Scene?.UserObject is GameCoreScene coreScene)
        {
            foreach (Entity entity in coreScene.Entities)
            {
                var worldSession = entity.TryGet<WorldSessionComponent>();
                if (worldSession is null)
                    continue;

                var session = worldSession.OwnedSession;
                if (session.IsUnloading)
                    continue;

                var isClient = entity.TryGet<GameSessionClientComponent>() is not null;
                if (isClient)
                    client = session;

                if (entity.TryGet<GameSessionHostComponent>() is not null
                    || entity.TryGet<GameSessionDedicatedServerComponent>() is not null)
                {
                    server = session;
                }
                else if (!isClient)
                {
                    unmarkedServerCandidate = session;
                    unmarkedServerCandidateCount++;
                }
            }

            if (server is null && unmarkedServerCandidateCount == 1)
                server = unmarkedServerCandidate;
        }

        if (!ReferenceEquals(client, Client))
            Log.Write(client != null ? "Client session attached." : "Client session gone.");
        if (!ReferenceEquals(server, Server))
            Log.Write(server != null ? "Server session attached." : "No server session (menu, or joined someone else's game).");
        Client = client;
        Server = server;
    }
}
