using System.Numerics;
using Content.Client.Graphics;
using Content.Shared._Mono.Body;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Body;

public sealed partial class AugmentVisualSystem : EntitySystem
{
    [Dependency] private ILightManager _lighting = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const int MaxWaves = 6;
    private const float Lifetime = 0.34f;
    [Dependency] private SpriteSystem _sprites = default!;
    private static ProtoId<ShaderPrototype> LockShader = "MieyoLock";
    private static ProtoId<ShaderPrototype> BypassShader = "MieyoBypass";
    private record struct Wave(EntityCoordinates Origin, KineticWaveEvent Data, TimeSpan Start);
    private List<Wave> _waves = new(MaxWaves);

    public override void Initialize()
    {
        SubscribeNetworkEvent<KineticWaveEvent>(OnWave);
        SubscribeLocalEvent<TraumaLockedComponent, ComponentStartup>((uid, _, _) => SetEffect(uid, LockShader, true));
        SubscribeLocalEvent<TraumaLockedComponent, ComponentRemove>((uid, _, _) => SetEffect(uid, LockShader, false));
        SubscribeLocalEvent<TraumaBypassActiveComponent, ComponentStartup>((uid, _, _) => SetEffect(uid, BypassShader, true));
        SubscribeLocalEvent<TraumaBypassActiveComponent, ComponentShutdown>((uid, _, _) => SetEffect(uid, BypassShader, false));
        _overlays.AddOverlay(new Pressure(this));
        _overlays.AddOverlay(new Hardware(this));
        _overlays.AddOverlay(new Feedback(this));
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay<Pressure>();
        _overlays.RemoveOverlay<Hardware>();
        _overlays.RemoveOverlay<Feedback>();
    }

    private void SetEffect(EntityUid uid, ProtoId<ShaderPrototype> id, bool enabled)
    {
        if (TerminatingOrDeleted(uid) || !TryComp<SpriteComponent>(uid, out var sprite))
            return;
        if (!enabled)
        {
            _sprites.RemovePostShader((uid, sprite), id.Id);
            return;
        }
        _sprites.SetPostShader((uid, sprite), new SpriteComponent.PostShaderArgs(id.Id, _prototypes.Index(id).Instance())
        {
            Before = ContentPostShaderIds.BeforeOutlines,
            After = ContentPostShaderIds.AfterBaseEffects,
        });
    }

    private void OnWave(KineticWaveEvent ev)
    {
        if (_waves.Count == MaxWaves)
            _waves.RemoveAt(0);
        _waves.Add(new Wave(GetCoordinates(ev.Origin), ev, _clock.CurTime));
    }

    public override void Update(float frameTime)
    {
        while (_waves.Count > 0 && (_clock.CurTime - _waves[0].Start).TotalSeconds >= Lifetime)
            _waves.RemoveAt(0);
    }

    private ShaderInstance Shader(string id) => _prototypes.Index<ShaderPrototype>(id).InstanceUnique();

    private DrawVertexUV2D[] _quad = new DrawVertexUV2D[4];

    private void Strip(DrawingHandleWorld handle, Vector2 start, Vector2 offset, float radius, float alpha = 1f)
    {
        var normal = Vector2.Normalize(new Vector2(-offset.Y, offset.X)) * radius;
        var quad = _quad;
        quad[0] = new(start - normal, new Vector2(0, -1));
        quad[1] = new(start + normal, new Vector2(0, 1));
        quad[2] = new(start + offset - normal, new Vector2(1, -1));
        quad[3] = new(start + offset + normal, new Vector2(1, 1));
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleStrip, Texture.White, quad, Color.White.WithAlpha(alpha));
    }

    private sealed class Pressure(AugmentVisualSystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.WorldSpace;
        public override bool RequestScreenTexture => true;
        private ShaderInstance?[] _shaders = new ShaderInstance?[MaxWaves];

        protected override bool BeforeDraw(in OverlayDrawArgs args) => system._waves.Count > 0;

        protected override void Draw(in OverlayDrawArgs args)
        {
            if (ScreenTexture == null)
                return;
            var handle = args.WorldHandle;
            var transform = system._transform;
            var mask = args.Viewport.Eye is { DrawLight: true, DrawFov: true } && system._lighting.Enabled &&
                system._lighting.DrawHardFov && system.TryComp<MapComponent>(args.MapUid, out var map) && map.LightingEnabled;
            if (!Color.TryParse(system._config.GetCVar(CVars.RenderFOVColor), out var hidden))
                hidden = Color.Black;
            var i = 0;
            foreach (var (origin, wave, start) in system._waves)
            {
                if (!transform.IsValid(origin) || wave.Range <= 0)
                    continue;
                var center = transform.ToMapCoordinates(origin);
                if (center.MapId != args.MapId || !args.WorldAABB.Enlarged(wave.Range).Contains(center.Position))
                    continue;
                var axis = transform.GetWorldRotation(origin.EntityId).RotateVec(wave.Axis);
                var shader = _shaders[i++] ??= system.Shader("MieyoPressure");
                shader.StencilTestEnabled = mask;
                shader.SetParameter("maskFov", mask);
                shader.SetParameter("hiddenColor", hidden);
                shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
                shader.SetParameter("phase", (float) (system._clock.CurTime - start).TotalSeconds / Lifetime);
                shader.SetParameter("power", wave.Power);
                shader.SetParameter("cutoff", wave.Cosine);
                handle.UseShader(shader);
                system.Strip(handle, center.Position, axis * wave.Range, wave.Range);
            }
            handle.UseShader(null);
        }

        protected override void DisposeBehavior()
        {
            foreach (var shader in _shaders)
                shader?.Dispose();
        }
    }

    private sealed class Hardware(AugmentVisualSystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
        private ShaderInstance?[] _flow = new ShaderInstance?[3];

        protected override void Draw(in OverlayDrawArgs args)
        {
            var handle = args.WorldHandle;
            var transform = system._transform;
            var bounds = args.WorldAABB.Enlarged(2);
            var links = system.EntityQueryEnumerator<CirculatoryFlowComponent, TransformComponent>();
            while (links.MoveNext(out _, out var flow, out var donor))
            {
                if (donor.MapID != args.MapId || !system.TryComp(flow.Recipient, out TransformComponent? patient) || patient.MapID != args.MapId)
                    continue;
                var from = transform.GetWorldPosition(donor);
                var offset = transform.GetWorldPosition(patient) - from;
                if (!bounds.Contains(from) || offset.LengthSquared() is < 0.01f or > 9f)
                    continue;
                var index = (int) flow.Mode;
                if (_flow[index] == null)
                {
                    var shader = system.Shader("MieyoFlow");
                    shader.SetParameter("mode", (float) index);
                    _flow[index] = shader;
                }
                handle.UseShader(_flow[index]);
                system.Strip(handle, from, offset, 0.15f, flow.Transferring ? 1f : 0.58f);
            }
            handle.UseShader(null);
        }

        protected override void DisposeBehavior()
        {
            foreach (var shader in _flow)
                shader?.Dispose();
        }
    }

    private sealed class Feedback(AugmentVisualSystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.ScreenSpace;
        private ShaderInstance? _shader;

        protected override void Draw(in OverlayDrawArgs args)
        {
            if (system._player.LocalEntity is not { } uid || !system.TryComp<EyeComponent>(uid, out var eye) ||
                args.Viewport.Eye != eye.Eye || args.ViewportControl == null)
                return;
            var now = system._clock.CurTime;
            var signal = Vector4.Zero;
            var hit = 0f;
            var release = 0f;
            if (system.TryComp<KineticHeartComponent>(uid, out var heart) && heart.Capacity > 0)
            {
                var charge = heart.ChargeAt(now);
                if (charge >= heart.Minimum)
                {
                    var age = (float) (now - heart.LastHit).TotalSeconds;
                    signal.X = charge / heart.Capacity * Math.Clamp(1f - age * 1.5f, 0f, 1f);
                }
            }
            if (system.TryComp<DeferredTraumaComponent>(uid, out var debt) && debt.Stored > 0 && debt.End > now)
            {
                var load = debt.Stored.Float() / Math.Max(1f, debt.Capacity.Float());
                var age = (float) (now - debt.Release).TotalSeconds;
                if (age < 0)
                {
                    signal.W = Math.Clamp(1 - (float) (now - debt.LastIntake).TotalSeconds * 2.6f, 0, 1);
                    signal.Y = signal.W * load;
                }
                else
                    release = Math.Max(0, 1 - age * 2.4f);
            }
            if (system.TryComp<AdaptivePlatingComponent>(uid, out var plate) && plate.Expires > now && plate.Hits > 0)
            {
                var left = (float) (plate.Expires - now).TotalSeconds;
                hit = Math.Clamp(1 - ((float) plate.Memory.TotalSeconds - left) * 1.8f, 0, 1);
                if (hit > 0)
                    signal.Z = plate.Blocked > 0 ? plate.Hits / (float) Math.Max(1, plate.Limit) : -1f;
            }
            var recoil = 0f;
            var energy = 0f;
            foreach (var (origin, wave, start) in system._waves)
            {
                var age = (float) (now - start).TotalSeconds;
                if (age is < 0 or > 0.32f || !system._transform.IsValid(origin))
                    continue;
                var center = system._transform.ToMapCoordinates(origin);
                if (center.MapId != args.MapId)
                    continue;
                var offset = system._transform.GetWorldPosition(uid) - center.Position;
                var distance = offset.Length();
                if (distance > 0.75f || age > 0.32f * (1 - recoil))
                    continue;
                recoil = 1 - age / 0.32f;
                energy = wave.Power * (1 - distance / 0.75f);
            }
            if (signal == Vector4.Zero && release == 0 && recoil == 0)
                return;
            _shader ??= system.Shader("MieyoFeedback");
            _shader.SetParameter("levels", signal);
            _shader.SetParameter("transients", new Vector4(hit, release, recoil, energy));
            var handle = args.ScreenHandle;
            handle.UseShader(_shader);
            handle.DrawRect(args.ViewportBounds, Color.White);
            handle.UseShader(null);
        }

        protected override void DisposeBehavior() => _shader?.Dispose();
    }
}
