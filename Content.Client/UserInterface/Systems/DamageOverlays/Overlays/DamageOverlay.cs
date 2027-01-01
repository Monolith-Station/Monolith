using System.Numerics;
using Content.Shared._DV.CCVars;
using Content.Shared._Mono.Damage;
using Content.Shared.CCVar;
using Content.Shared.Mobs;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client.UserInterface.Systems.DamageOverlays.Overlays;

// Mono - Fully redid
public sealed partial class DamageOverlay : Overlay
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IPlayerManager _playerManager = default!;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;

    private static ProtoId<ShaderPrototype> _shaderId = "MonoDamageFeedback";
    private ShaderInstance _shader;
    private float _impact;
    private float _previousPain;
    private float _impactDecay;
    private float _impactScale;
    private float _sensorFailureRate;
    private bool _wasCritical;
    private float _pain;
    private float _oxygen;
    private float _critical;

    public bool Synthetic { get; private set; }
    public MobState State;
    public float BruteLevel;
    public float OxygenLevel;
    public float CritLevel;
    public float Death;
    public float Revival;

    public DamageOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypeManager.Index(_shaderId).InstanceUnique();
    }

    public void SetProfile(bool synthetic, Color tint, DamageFeedbackPrototype settings)
    {
        Synthetic = synthetic;
        ZIndex = synthetic ? -1 : 1;
        _sensorFailureRate = 1f / settings.SensorFailureDuration;
        _impactDecay = 1f / settings.ImpactDuration;
        _impactScale = 1f / settings.FullImpactDamage;
        var linear = Color.FromSrgb(tint);
        var peak = MathF.Max(0.04f, MathF.Max(linear.R, MathF.Max(linear.G, linear.B)));
        _shader.SetParameter("profile", new Vector4(linear.R / peak, linear.G / peak, linear.B / peak, synthetic ? 1f : 0f));
    }

    public void Reset()
    {
        State = MobState.Invalid;
        _wasCritical = false;
        _pain = _previousPain = _impact = _oxygen = _critical = 0f;
        BruteLevel = OxygenLevel = CritLevel = Death = Revival = 0f;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        var step = MathF.Min(1f, args.DeltaSeconds * 5f);
        var critical = State == MobState.Critical;
        var level = critical ? 1f + CritLevel : BruteLevel;
        var delta = level - _previousPain;
        _impact = MathF.Max(0f, _impact - args.DeltaSeconds * _impactDecay);
        if (critical && !_wasCritical)
            _impact = 1f;
        else if (delta > 0f)
            _impact = MathF.Max(_impact, MathF.Sqrt(MathF.Min(1f, delta * _impactScale)));
        _previousPain = level;
        _wasCritical = critical;
        _pain = MathF.Max(BruteLevel, _pain + (BruteLevel - _pain) * step);
        _oxygen += (OxygenLevel - _oxygen) * step;
        if (!critical)
            _critical *= 1f - step;
        else if (Synthetic)
            _critical = MathF.Min(1f, _critical + args.DeltaSeconds * _sensorFailureRate);
        else
            _critical = 1f;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return (_pain > 0.001f || _oxygen > 0.035f || _critical > 0.001f || Death > 0f || Revival > 0f)
            && _entityManager.TryGetComponent(_playerManager.LocalEntity, out EyeComponent? eye)
            && args.Viewport.Eye == eye.Eye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        _shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        _shader.SetParameter("injury", new Vector4(_pain, _oxygen, _critical, CritLevel));
        _shader.SetParameter("transition", new Vector2(Death, Revival));
        var reduced = _config.GetCVar(CCVars.ReducedMotion) || Synthetic && _config.GetCVar(DCCVars.NoVisionFilters);
        var motion = reduced ? 0f : 1f;
        _shader.SetParameter("response", new Vector3(motion, _config.GetCVar(CCVars.ScreenShakeIntensity), _impact));
        _shader.SetParameter("strength", _config.GetCVar(CCVars.DamageOverlayIntensity));/// Monolith
        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }
}
