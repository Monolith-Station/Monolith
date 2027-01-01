using Content.Server.Mind;
using Content.Server.Polymorph.Components;
using Content.Shared.Actions;
using Content.Shared.Coordinates;
using Content.Shared.IdentityManagement;
using Content.Shared.Inventory;
using Content.Shared.Inventory.VirtualItem;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Content.Shared.Polymorph;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server.Polymorph.Systems;

public sealed partial class ConfiguredPolymorphActionEvent : InstantActionEvent
{
    [DataField(required: true)]
    public PolymorphConfiguration Configuration = default!;
}

public sealed partial class PolymorphSystem
{
    private void InitializeConfiguredPolymorphs()
    {
        SubscribeLocalEvent<PolymorphableComponent, ConfiguredPolymorphActionEvent>(OnConfiguredAction);
        SubscribeLocalEvent<PolymorphedEntityComponent, EntityTerminatingEvent>(OnFormTerminating, before: [typeof(MindSystem)]);
    }

    private void OnFormTerminating(Entity<PolymorphedEntityComponent> ent, ref EntityTerminatingEvent args)
    {
        if (!ent.Comp.Configuration.RevertOnDelete || ent.Comp.Reverted)
            return;

        var transform = Transform(ent);
        if (transform.MapUid == PausedMap || !_transform.TryGetMapOrGridCoordinates(ent, out var destination, transform))
            return;

        Revert((ent.Owner, ent.Comp), destination.Value);
    }

    private void RescueFormItems(EntityUid form, EntityUid original, EntityCoordinates destination, bool transfer)
    {
        if (_inventory.TryGetContainerSlotEnumerator(form, out var slots))
        {
            var equip = transfer && HasComp<InventoryComponent>(original);
            while (slots.MoveNext(out var slot))
            {
                if (slot.ContainedEntity is { } item && RescueItem(item, slot, destination) && equip)
                    _inventory.TryEquip(original, item, slot.ID, silent: true, force: true);
            }
        }

        foreach (var item in _hands.EnumerateHeld(form))
        {
            if (_container.TryGetContainingContainer(form, item, out var hand) && RescueItem(item, hand, destination) && transfer)
                _hands.TryPickupAnyHand(original, item, checkActionBlocker: false);
        }
    }

    private bool RescueItem(EntityUid item, BaseContainer source, EntityCoordinates destination)
    {
        if (TerminatingOrDeleted(item) || HasComp<VirtualItemComponent>(item) ||
            !_container.Remove(item, source, reparent: false, force: true) || TerminatingOrDeleted(item) ||
            Transform(item).ParentUid != source.Owner || _container.IsEntityInContainer(item))
            return false;

        _transform.SetCoordinates(item, destination);
        return !TerminatingOrDeleted(item) && !_container.IsEntityInContainer(item);
    }

    private static bool CanRepeat(PolymorphConfiguration current, PolymorphConfiguration next)
    {
        if (next.IgnoreAllowRepeatedMorphs is { } bypass)
            return bypass || current.AllowRepeatedMorphs;

        return next.AllowRepeatedMorphs;
    }

    private void ShowPolymorphEffects(EntityUid oldEntity, EntityUid newEntity, EntProtoId? effect, LocId? popup)
    {
        if (effect != null)
            SpawnAttachedTo(effect, newEntity.ToCoordinates());

        if (popup != null)
            _popup.PopupEntity(Loc.GetString(popup.Value,
                ("parent", Identity.Entity(oldEntity, EntityManager)),
                ("child", Identity.Entity(newEntity, EntityManager))), newEntity);
    }

    private EntityUid? AddPolymorphAction(EntityUid target, EntProtoId entity, InstantActionEvent ev)
    {
        EntityUid? actionId = null;
        if (!_proto.TryIndex(entity, out var prototype) ||
            !_actions.AddAction(target, ref actionId, out var action, RevertPolymorphId, target) ||
            action is not InstantActionComponent instant)
            return null;

        var meta = MetaData(actionId.Value);
        _metaData.SetEntityName(actionId.Value, Loc.GetString("polymorph-self-action-name", ("target", prototype.Name)), meta);
        _metaData.SetEntityDescription(actionId.Value, Loc.GetString("polymorph-self-action-description", ("target", prototype.Name)), meta);
        instant.Icon = new SpriteSpecifier.EntityPrototype(entity);
        instant.Event = ev;
        if (ev is ConfiguredPolymorphActionEvent configured)
            instant.UseDelay = TimeSpan.FromSeconds(configured.Configuration.Delay);
        return actionId;
    }

    public bool AddConfiguredAction(EntityUid target, string id, PolymorphConfiguration config)
    {
        var component = EnsureComp<PolymorphableComponent>(target);
        var actions = component.ConfiguredActions ??= new();
        if (actions.ContainsKey(id))
            return false;

        var ev = new ConfiguredPolymorphActionEvent { Configuration = config };
        if (AddPolymorphAction(target, config.Entity, ev) is not { } action)
            return false;

        actions.Add(id, action);
        return true;
    }

    public bool RemoveConfiguredAction(EntityUid target, string id)
    {
        if (TryComp<PolymorphableComponent>(target, out var component) &&
            component.ConfiguredActions?.Remove(id, out var action) == true)
        {
            _actions.RemoveAction(target, action);
            QueueDel(action);
            return true;
        }
        return false;
    }

    public bool SetPrototypeAction(EntityUid target, ProtoId<PolymorphPrototype> id, bool enable)
    {
        if (TerminatingOrDeleted(target))
            return false;

        if (enable)
        {
            var component = EnsureComp<PolymorphableComponent>(target);
            CreatePolymorphAction(id, (target, component));
            return component.PolymorphActions?.ContainsKey(id) == true;
        }

        if (!TryComp<PolymorphableComponent>(target, out var existing) || existing.PolymorphActions?.ContainsKey(id) != true)
            return false;
        RemovePolymorphAction(id, (target, existing));
        return true;
    }

    private void OnConfiguredAction(Entity<PolymorphableComponent> ent, ref ConfiguredPolymorphActionEvent args)
    {
        if (!args.Handled && ent.Comp.ConfiguredActions?.ContainsValue(args.Action.Owner) == true)
            args.Handled = PolymorphEntity(ent, args.Configuration) != null;
    }
}
