using Content.Shared._CE.ZLevels.Core.Components;
using System.Linq;
using Content.Server.Administration.Logs;
using Content.Server.Station.Systems;
using Content.Server.Radio.EntitySystems;
using Content.Shared.Access.Systems;
using Content.Shared.Popups;
using Content.Shared.Research.Components;
using Content.Shared.Research.Systems;
using JetBrains.Annotations;
using Robust.Server.GameObjects;
using Robust.Shared.Timing;

namespace Content.Server.Research.Systems
{
    [UsedImplicitly]
    public sealed partial class ResearchSystem : SharedResearchSystem
    {
        [Dependency] private IAdminLogManager _adminLog = default!;
        [Dependency] private IGameTiming _timing = default!;
        [Dependency] private AccessReaderSystem _accessReader = default!;
        [Dependency] private UserInterfaceSystem _uiSystem = default!;
        [Dependency] private SharedPopupSystem _popup = default!;
        [Dependency] private RadioSystem _radio = default!;
        [Dependency] private StationSystem _station = default!;
        [Dependency] private EntityLookupSystem _lookup = default!;

        public override void Initialize()
        {
            base.Initialize();
            InitializeClient();
            InitializeConsole();
            InitializeSource();
            InitializeServer();

            SubscribeLocalEvent<TechnologyDatabaseComponent, ResearchRegistrationChangedEvent>(OnDatabaseRegistrationChanged);
        }

        /// <summary>
        /// Gets the names of all the servers.
        /// </summary>
        /// <returns></returns>
        public string[] GetServerNames()
        {
            var allServers = EntityQuery<ResearchServerComponent>(true).ToArray();
            var list = new string[allServers.Length];

            for (var i = 0; i < allServers.Length; i++)
            {
                list[i] = allServers[i].ServerName;
            }

            return list;
        }

        /// <summary>
        /// Gets the ids of all the servers
        /// </summary>
        /// <returns></returns>
        public int[] GetServerIds()
        {
            var allServers = EntityQuery<ResearchServerComponent>(true).ToArray();
            var list = new int[allServers.Length];

            for (var i = 0; i < allServers.Length; i++)
            {
                list[i] = allServers[i].Id;
            }

            return list;
        }

        private bool IsPlanetary(EntityUid uid) => HasComp<CEZMapComponent>(Transform(uid).GridUid);

        private EntityUid? ResearchNetwork(EntityUid uid) =>
            IsPlanetary(uid) ? Transform(uid).GridUid : _station.GetOwningStation(uid) ?? Transform(uid).GridUid;

        private ResearchClientBoundInterfaceState GetServerSelection(EntityUid client, int selectedId)
        {
            if (IsPlanetary(client))
                return new ResearchClientBoundInterfaceState(0, [], [], selectedId, requiresCode: true);

            var names = new List<string>();
            var ids = new List<int>();
            if (ResearchNetwork(client) is { } network)
            {
                var servers = EntityQueryEnumerator<ResearchServerComponent>();
                while (servers.MoveNext(out var uid, out var server))
                {
                    if (ResearchNetwork(uid) != network)
                        continue;

                    names.Add(server.ServerName);
                    ids.Add(server.Id);
                }
            }

            return new ResearchClientBoundInterfaceState(names.Count, names.ToArray(), ids.ToArray(), selectedId);
        }

        public override void Update(float frameTime)
        {
            var query = EntityQueryEnumerator<ResearchServerComponent>();
            while (query.MoveNext(out var uid, out var server))
            {
                if (server.NextUpdateTime > _timing.CurTime)
                    continue;
                server.NextUpdateTime = _timing.CurTime + server.ResearchConsoleUpdateTime;

                UpdateServer(uid, (int) server.ResearchConsoleUpdateTime.TotalSeconds, server);
            }
        }
    }
}
