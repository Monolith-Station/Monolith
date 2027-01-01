using Content.Shared.Destructible;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Verbs;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sandbox;

[RegisterComponent, NetworkedComponent]
public sealed partial class SandboxRackComponent : Component
{
    [DataField(required: true)] public string[] Slots = default!;
    [DataField(required: true)] public TimeSpan Delay;
    [DataField] public SoundSpecifier? InsertSound;
    [DataField] public SoundSpecifier? EjectSound;
}

[Serializable, NetSerializable]
public sealed partial class SandboxRackEvent : DoAfterEvent
{
    public NetEntity? Eject;

    public override DoAfterEvent Clone() => new SandboxRackEvent { Eject = Eject };
}

public sealed partial class SandboxRackSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SandboxRackComponent, InteractUsingEvent>(OnInsert);
        SubscribeLocalEvent<SandboxRackComponent, InteractHandEvent>(OnTake);
        SubscribeLocalEvent<SandboxRackComponent, GetVerbsEvent<InteractionVerb>>(OnVerbs);
        SubscribeLocalEvent<SandboxRackComponent, SandboxRackEvent>(OnFinish);
        SubscribeLocalEvent<SandboxRackComponent, DestructionEventArgs>(OnDestroyed);
    }

    private void OnInsert(Entity<SandboxRackComponent> ent, ref InteractUsingEvent args)
    {
        if (!args.Handled && HasComp<SandboxLoadComponent>(args.Used))
            args.Handled = Start(ent, args.User, args.Used, null);
    }

    private void OnTake(Entity<SandboxRackComponent> ent, ref InteractHandEvent args)
    {
        if (args.Handled)
            return;

        foreach (var id in ent.Comp.Slots)
        {
            if (_containers.GetContainer(ent, id) is not ContainerSlot { ContainedEntity: { } item })
                continue;

            args.Handled = Start(ent, args.User, null, item);
            return;
        }
    }

    private void OnVerbs(Entity<SandboxRackComponent> ent, ref GetVerbsEvent<InteractionVerb> args)
    {
        if (args.Hands == null || !args.CanAccess || !args.CanInteract)
            return;

        var user = args.User;
        if (args.Using is { } round)
        {
            if (HasComp<SandboxLoadComponent>(round) && FindSlot(ent, null) != null)
            {
                args.Verbs.Add(new InteractionVerb
                {
                    Text = Loc.GetString("place-item-verb-text", ("subject", Name(round))),
                    IconEntity = GetNetEntity(round),
                    Act = () => Start(ent, user, round, null),
                });
            }
            return;
        }

        foreach (var id in ent.Comp.Slots)
        {
            if (_containers.GetContainer(ent, id) is not ContainerSlot { ContainedEntity: { } item })
                continue;

            args.Verbs.Add(new InteractionVerb
            {
                Text = Loc.GetString("take-item-verb-text", ("subject", Name(item))),
                IconEntity = GetNetEntity(item),
                Act = () => Start(ent, user, null, item),
            });
        }
    }

    private ContainerSlot? FindSlot(Entity<SandboxRackComponent> ent, EntityUid? eject)
    {
        foreach (var id in ent.Comp.Slots)
        {
            if (_containers.GetContainer(ent, id) is ContainerSlot slot && slot.ContainedEntity == eject)
                return slot;
        }

        return null;
    }

    private bool Start(Entity<SandboxRackComponent> ent, EntityUid user, EntityUid? used, EntityUid? eject)
    {
        if (_hands.GetActiveItem(user) != used || FindSlot(ent, eject) == null ||
            used is { } held && !_hands.CanDrop(user, held) ||
            eject is { } item && !_hands.CanPickupAnyHand(user, item))
            return false;

        var ev = new SandboxRackEvent { Eject = GetNetEntity(eject) };
        return _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, ent.Comp.Delay, ev, ent, ent, used)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
        });
    }

    private void OnFinish(Entity<SandboxRackComponent> ent, ref SandboxRackEvent args)
    {
        if (args.Handled || args.Cancelled || args.Target != ent.Owner ||
            _hands.GetActiveItem(args.User) != args.Used || !_interaction.InRangeUnobstructed(args.User, ent.Owner))
            return;

        var eject = GetEntity(args.Eject);
        if (FindSlot(ent, eject) is not { } slot)
            return;

        if (eject is { } item)
        {
            if (!_hands.TryPickupAnyHand(args.User, item))
                return;
        }
        else if (args.Used is not { } used || !HasComp<SandboxLoadComponent>(used) ||
                 !_hands.TryDropIntoContainer(args.User, used, slot))
            return;

        args.Handled = true;
        _audio.PlayPredicted(eject == null ? ent.Comp.InsertSound : ent.Comp.EjectSound, ent, args.User);
    }

    private void OnDestroyed(Entity<SandboxRackComponent> ent, ref DestructionEventArgs args)
    {
        foreach (var id in ent.Comp.Slots)
            _containers.EmptyContainer(_containers.GetContainer(ent, id));
    }
}
