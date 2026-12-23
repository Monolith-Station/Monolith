/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Numerics;
using Content.Client.Viewport;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._CE.ZLevels.Core.Overlays;

public sealed partial class CEZLevelBlurOverlay : Overlay
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IEntityManager _entity = default!;
    private readonly ShaderInstance _blurShader;

    public override bool RequestScreenTexture => true;
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    private readonly ProtoId<ShaderPrototype> _zBlurShader = "CEZBlur";

    public CEZLevelBlurOverlay()
    {
        ZIndex = 0;
        IoCManager.InjectDependencies(this);
        _blurShader = _proto.Index(_zBlurShader).InstanceUnique();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not ScalingViewport.ZEye zeye)
            return false;

        if (zeye.Primary || zeye.Depth >= 0)
            return false;

        if (args.MapId == MapId.Nullspace)
            return false;

        return true;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null || args.Viewport.Eye is not ScalingViewport.ZEye eye)
            return;

        var ambientColor = new Vector3(0, 0, 1);

        if (_entity.TryGetComponent<MapLightComponent>(args.MapUid, out var mapLight))
        {
            ambientColor = new Vector3(
                mapLight.AmbientLightColor.R,
                mapLight.AmbientLightColor.G,
                mapLight.AmbientLightColor.B);
        }

        _blurShader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        _blurShader.SetParameter("BLUR_COLOR", ambientColor);
        _blurShader.SetParameter("STRENGTH", Math.Clamp(-eye.Depth, 0f, 1f));

        var worldHandle = args.WorldHandle;
        worldHandle.UseShader(_blurShader);
        worldHandle.DrawRect(args.WorldBounds, Color.White);
        worldHandle.UseShader(null);
    }

    internal static Vector3 DepthTint(Vector3 ambient, float depth)
    {
        var fullPasses = MathF.Floor(depth);
        var tint = Vector3.Lerp(Vector3.One, ambient, 0.3f);
        return new Vector3(MathF.Pow(tint.X, fullPasses), MathF.Pow(tint.Y, fullPasses), MathF.Pow(tint.Z, fullPasses))
            * Vector3.Lerp(Vector3.One, tint, depth - fullPasses);
    }

    protected override void DisposeBehavior()
    {
        _blurShader.Dispose();
        base.DisposeBehavior();
    }
}
