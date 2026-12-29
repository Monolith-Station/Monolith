// SPDX-FileCopyrightText: 2025 BombasterDS <deniskaporoshok@gmail.com>
// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Goob.Footprints;
using Robust.Client.GameObjects;
using Robust.Client.GameStates;

namespace Content.Client._Goob.Footprints;

// Mono - Goobstation #2389, Corvax Next #205 and #266 by ProtoFN (FireNameFN)
public sealed partial class FootprintSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprites = default!;

    private HashSet<EntityUid> _pending = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FootprintComponent, AfterAutoHandleStateEvent>(OnState);
        SubscribeLocalEvent<FootprintComponent, ReenteredPvsEvent>(OnReentered);
        SubscribeLocalEvent<FootprintComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnState(Entity<FootprintComponent> entity, ref AfterAutoHandleStateEvent args)
    {
        _pending.Add(entity.Owner);
    }

    private void OnReentered(Entity<FootprintComponent> entity, ref ReenteredPvsEvent args)
    {
        _pending.Add(entity.Owner);
    }

    private void OnShutdown(Entity<FootprintComponent> entity, ref ComponentShutdown args)
    {
        _pending.Remove(entity.Owner);
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_pending.Count == 0)
            return;

        foreach (var uid in _pending)
        {
            if (TryComp<FootprintComponent>(uid, out var footprint) && TryComp<SpriteComponent>(uid, out var sprite))
                UpdateSprite(uid, sprite, footprint);
        }
        _pending.Clear();
    }

    private void UpdateSprite(EntityUid uid, SpriteComponent sprite, FootprintComponent footprint)
    {
        Entity<SpriteComponent?> entity = (uid, sprite);
        var count = footprint.Footprints.Count;
        for (var i = sprite.LayerData.Count - 1; i >= count; i--)
            _sprites.RemoveLayer(entity, i);

        for (var i = 0; i < count; i++)
        {
            var mark = footprint.Footprints[i];
            var image = mark.Standing ? footprint.Foot : footprint.Body;
            if (i >= sprite.LayerData.Count)
                _sprites.AddLayer(entity, image);
            else
                _sprites.LayerSetSprite(entity, i, image);

            _sprites.LayerSetOffset(entity, i, mark.Offset);
            _sprites.LayerSetRotation(entity, i, mark.Rotation);
            _sprites.LayerSetColor(entity, i, mark.Color);
        }
    }
}
