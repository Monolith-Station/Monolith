using Content.Server._Mono.Research.PointDiskPrinter.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Research.Disk;
using Content.Server.Research.Systems;
using Content.Shared._Mono.Research;
using Content.Shared.Cargo.Components;
using Content.Shared.Research.Components;
using Content.Shared.UserInterface;
using Robust.Server.Audio;
using Robust.Server.GameObjects;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Research.PointDiskPrinter.Systems;

public sealed partial class PointDiskConsoleSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private ResearchSystem _research = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private MetaDataSystem _metaData = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PointDiskConsoleComponent, PointDiskConsolePrintDiskMessage>(OnPrintDisk);
        SubscribeLocalEvent<PointDiskConsoleComponent, ResearchServerPointsChangedEvent>(OnPointsChanged);
        SubscribeLocalEvent<PointDiskConsoleComponent, ResearchRegistrationChangedEvent>(OnRegistrationChanged);
        SubscribeLocalEvent<PointDiskConsoleComponent, BeforeActivatableUIOpenEvent>(OnBeforeUiOpen);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<PointDiskConsolePrintingComponent, PointDiskConsoleComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var printing, out var console, out var xform))
        {
            if (printing.FinishTime > _timing.CurTime)
                continue;

            var points = printing.Points;
            var prototype = console.FixedDisks.GetValueOrDefault(points, console.DiskPrototype);
            var disk = SpawnAttachedTo(prototype, xform.Coordinates);
            if (TryComp<ResearchDiskComponent>(disk, out var data) && data.Points != points)
            {
                if (data.Points > 0 && TryComp<StaticPriceComponent>(disk, out var price))
                    price.Price = price.Price * points / data.Points;

                data.Points = points;
                _metaData.SetEntityName(disk, $"research point disk ({points})");
                _metaData.SetEntityDescription(disk, $"A disk for the R&D server containing {points} points.");
            }

            RemComp(uid, printing);
            UpdateUserInterface(uid, console);
        }
    }

    private void OnPrintDisk(EntityUid uid, PointDiskConsoleComponent component, PointDiskConsolePrintDiskMessage args)
    {
        if (args.Points <= 0 || args.Points > component.MaxPoints ||
            !this.IsPowered(uid, EntityManager) ||
            HasComp<PointDiskConsolePrintingComponent>(uid) ||
            !_research.TryGetClientServer(uid, out var server, out var serverComp) ||
            serverComp.Points < args.Points)
        {
            return;
        }

        var printing = EnsureComp<PointDiskConsolePrintingComponent>(uid);
        printing.Points = args.Points;
        printing.FinishTime = _timing.CurTime + component.PrintDuration;

        _research.ModifyServerPoints(server.Value, -args.Points, serverComp);
        _audio.PlayPvs(component.PrintSound, uid);
    }

    private void OnPointsChanged(EntityUid uid, PointDiskConsoleComponent component, ref ResearchServerPointsChangedEvent args)
    {
        if (_ui.IsUiOpen(uid, PointDiskConsoleUiKey.Key))
            UpdateUserInterface(uid, component);
    }

    private void OnRegistrationChanged(EntityUid uid, PointDiskConsoleComponent component, ref ResearchRegistrationChangedEvent args)
    {
        UpdateUserInterface(uid, component);
    }

    private void OnBeforeUiOpen(EntityUid uid, PointDiskConsoleComponent component, BeforeActivatableUIOpenEvent args)
    {
        UpdateUserInterface(uid, component);
    }

    private void UpdateUserInterface(EntityUid uid, PointDiskConsoleComponent component)
    {
        var points = _research.TryGetClientServer(uid, out _, out var server) ? server.Points : 0;
        var state = new PointDiskConsoleBoundUserInterfaceState(points, component.MaxPoints, HasComp<PointDiskConsolePrintingComponent>(uid));
        _ui.SetUiState(uid, PointDiskConsoleUiKey.Key, state);
    }
}
