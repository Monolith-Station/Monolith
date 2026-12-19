using System.Numerics;
using Content.Client._CE.Planets.Shields;
using Content.Shared._Mono.PowerTransmission;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.PowerTransmission;

internal sealed class PowerTransmissionBeamOverlay : Overlay
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private static readonly CEShieldStartupVisuals Startup = CEPlanetaryShieldBeamOverlay.Startup;
    private static readonly CEShieldStartupTimeline Timeline = Startup.GetTimeline().FinishAt(PowerTransmissionBeamComponent.ChargeSeconds);
    private sealed class BeamShader(ShaderInstance shader)
    {
        public readonly ShaderInstance Shader = shader;
        public readonly Vector2[] Centers = new Vector2[8];
        public readonly Vector2[] Axes = new Vector2[8];
        public readonly Vector2[] Sides = new Vector2[8];
        public readonly Vector2[] Cuts = new Vector2[8];
    }

    private readonly List<BeamShader> _shaders = new();
    private readonly Vector2[] _corners = new Vector2[4];
    private readonly DrawVertexUV2DColor[] _flecks = FleckQuads();
    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public PowerTransmissionBeamOverlay()
    {
        IoCManager.InjectDependencies(this);
        ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.SmallObjects;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var index = 0;
        var query = _entities.EntityQueryEnumerator<PowerTransmissionBeamComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var beam, out var xform))
        {
            if (xform.MapID != args.MapId || _entities.IsQueuedForDeletion(uid))
                continue;

            var length = Vector2.Distance(beam.Start, beam.End);
            if (length < 0.001f)
                continue;

            if (beam.CutAt is not { } cutAt)
            {
                DrawBeam(args, beam, length, -1f, false, ref index);
                continue;
            }

            if (!beam.ChargedAt(cutAt))
                continue;

            var elapsed = _timing.CurTime - (beam.VisualCutAt ?? cutAt);
            var cut = Math.Max(0f, (float) elapsed.TotalSeconds / PowerTransmissionBeamComponent.CutSeconds);
            if (cut >= 1f)
                continue;

            DrawBeam(args, beam, length, cut, false, ref index);
            if (!beam.Manual)
                DrawBeam(args, beam, length, cut, true, ref index);
        }

        if (index > 0)
            args.WorldHandle.UseShader(null);
    }

    private void DrawBeam(in OverlayDrawArgs args, PowerTransmissionBeamComponent beam, float length,
        float cut, bool receiver, ref int index)
    {
        const float extent = 1.2f;
        var direction = (beam.End - beam.Start) / length;
        var origin = beam.Start;

        // Once the beam splits, each half follows its barrel independently.
        if (cut >= 0f && _entities.TryGetEntity(receiver ? beam.EndEmitter : beam.StartEmitter, out var emitter) &&
            _entities.TryGetComponent(emitter, out TransformComponent? mount) && mount.MapID == args.MapId)
        {
            var (position, angle) = _entities.System<SharedTransformSystem>().GetWorldPositionRotation(mount);
            direction = angle.RotateVec(receiver ? -Vector2.UnitY : Vector2.UnitY);
            origin = receiver ? position - direction * length : position;
        }

        var start = origin + direction * (receiver ? length * 0.5f : -extent);
        var end = origin + direction * (cut >= 0f && !receiver && !beam.Manual ? length * 0.5f : length + extent);
        var bounds = new Box2(Vector2.Min(start, end), Vector2.Max(start, end)).Enlarged(extent);
        if (!args.WorldAABB.Intersects(bounds))
            return;

        var elapsed = Math.Max(0f, (float) (_timing.CurTime - beam.StartedAt).TotalSeconds);
        var charge = Math.Min(1f, elapsed / PowerTransmissionBeamComponent.ChargeSeconds);
        var burstAge = cut >= 0f ? cut * PowerTransmissionBeamComponent.CutSeconds : elapsed - 2f;
        var burstPhase = burstAge / 0.75f;
        var side = new Vector2(direction.Y, -direction.X) * extent;
        _corners[0] = start - side;
        _corners[1] = start + side;
        _corners[2] = end + side;
        _corners[3] = end - side;

        if (index == _shaders.Count)
            _shaders.Add(new BeamShader(CreateShader()));
        var batch = _shaders[index++];
        var shader = batch.Shader;
        shader.SetParameter("START", origin);
        shader.SetParameter("AXIS", direction);
        // Manual fire only renders the source half, with no second barrel or inward motes at the tip.
        shader.SetParameter("SPAN", beam.Manual ? 2f * length : length);
        shader.SetParameter("MANUAL_TIP", beam.Manual ? length : 0f);
        var count = Math.Min(batch.Centers.Length, beam.ShieldMasks.Length);
        for (var i = 0; i < count; i++)
        {
            var mask = beam.ShieldMasks[i];
            var center = mask.Center;
            var rotation = mask.Rotation;
            if (_entities.TryGetEntity(mask.Shield, out var shield) &&
                _entities.TryGetComponent(shield, out TransformComponent? xform) && xform.MapID == args.MapId)
                (center, rotation) = _entities.System<SharedTransformSystem>().GetWorldPositionRotation(xform);

            var relative = center - origin;
            batch.Centers[i] = new Vector2(Vector2.Dot(relative, direction), Vector2.Dot(relative, side / extent));
            var axis = (-rotation).RotateVec(direction);
            batch.Axes[i] = axis / mask.Radii;
            batch.Sides[i] = new Vector2(axis.Y, -axis.X) / mask.Radii;
            batch.Cuts[i] = new Vector2(mask.Distance, mask.Blocked);
        }
        shader.SetParameter("SHIELD_COUNT", (float) count);
        if (count > 0)
        {
            shader.SetParameter("SHIELD_CENTER", batch.Centers);
            shader.SetParameter("SHIELD_AXIS", batch.Axes);
            shader.SetParameter("SHIELD_SIDE", batch.Sides);
            shader.SetParameter("SHIELD_CUT", batch.Cuts);
            shader.SetParameter("SHIELD_FLOW", beam.Manual ? 1f : (float) Math.Sign(beam.FlowWatts));
        }
        shader.SetParameter("BURST_PHASE", burstPhase);
        Startup.ApplyMotes(shader, Timeline, elapsed);
        shader.SetParameter("CHARGE", charge);
        shader.SetParameter("CUT", cut);
        shader.SetParameter("FLOW", (float) (beam.FlowTime * Startup.FlowSpeed % (100 * Math.Tau)));
        shader.SetParameter("GLOW_PHASE", elapsed * Startup.FlowSpeed * 0.7f);
        shader.SetParameter("HELIX_PHASE", beam.HelixPhase);
        args.WorldHandle.UseShader(shader);
        args.WorldHandle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, _corners, Color.White);
        if (cut < 0f && Timeline.MotesVisible(elapsed) && length > 7.16f)
            args.WorldHandle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White,
                _flecks.AsSpan(0, beam.Manual ? _flecks.Length / 2 : _flecks.Length));
    }

    private static DrawVertexUV2DColor[] FleckQuads()
    {
        var count = Math.Max(Startup.MoteStartCount, Startup.MoteEndCount);
        var vertices = new DrawVertexUV2DColor[count * 2 * 6];
        Vector2[] corners = [new(-1, -1), new(1, -1), new(1, 1), new(-1, -1), new(1, 1), new(-1, 1)];
        var index = 0;
        for (var side = -1; side <= 1; side += 2)
        for (var id = 0; id < count; id++)
        foreach (var corner in corners)
            vertices[index++] = new DrawVertexUV2DColor(corner, Color.White) { UV2 = new Vector2(id, side) };
        return vertices;
    }

    private ShaderInstance CreateShader()
    {
        var shader = _prototypes.Index<ShaderPrototype>("PowerTransmissionBeam").InstanceUnique();
        var color = Startup.EnergyColor;
        shader.SetParameter("ENERGY_COLOR", new Vector3(color.R, color.G, color.B));
        return shader;
    }

    protected override void DisposeBehavior()
    {
        foreach (var batch in _shaders)
            batch.Shader.Dispose();
        _shaders.Clear();
        base.DisposeBehavior();
    }
}
