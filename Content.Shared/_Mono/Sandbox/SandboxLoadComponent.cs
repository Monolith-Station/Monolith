using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sandbox;

[RegisterComponent, NetworkedComponent]
public sealed partial class SandboxLoadComponent : Component
{
    [DataField(required: true)] public TimeSpan Delay;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class SandboxLauncherComponent : Component
{
}

public sealed partial class SandboxLoadSystem : EntitySystem
{
    [Dependency] private SharedGunSystem _guns = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SandboxLauncherComponent, InteractUsingEvent>(OnLoad, before: [_guns.GetType()]);
        SubscribeLocalEvent<SandboxLauncherComponent, SandboxLoadEvent>(OnLoaded);
    }

    private void OnLoad(Entity<SandboxLauncherComponent> ent, ref InteractUsingEvent args)
    {
        if (!args.Handled && TryComp<BallisticAmmoProviderComponent>(ent, out var ammo) &&
            _guns.CanLoadSandbox(ammo, args.Used) && _guns.StartSandboxLoad(args.User, ent, args.Used))
            args.Handled = true;
    }

    private void OnLoaded(Entity<SandboxLauncherComponent> ent, ref SandboxLoadEvent args)
    {
        if (TryComp<BallisticAmmoProviderComponent>(ent, out var ammo))
            _guns.FinishSandboxLoad((ent.Owner, ammo), args);
    }
}

[Serializable, NetSerializable]
public sealed partial class SandboxLoadEvent : SimpleDoAfterEvent
{
}
