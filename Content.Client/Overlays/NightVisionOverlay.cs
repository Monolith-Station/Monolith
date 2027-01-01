using System.Numerics;
// Mono Start
using Content.Client._Mono.Overlays;
using Content.Client._White.Overlays;
// Mono End
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client.Overlays;

/// <summary>
/// Fullscreen overlay that applies the night-vision shader to the rendered screen.
/// </summary>
public sealed partial class NightVisionOverlay : Overlay
{
    [Dependency] private IPrototypeManager _prototypeManager = default!;

    private static readonly ProtoId<ShaderPrototype> Shader = "NightVision";

    private readonly ShaderInstance _nightVisionShader;

    // Mono Start
    private static ProtoId<ShaderPrototype> LightShader = "NightVisionLight";
    private ShaderInstance _nightVisionLightShader;
    internal VisionAperture? Aperture => GogglesEnabled && ViewCircleRadius > 0f && ViewCircleCount > 0
        ? new VisionAperture(ViewCircleRadius, ViewCircleSpacing, ViewCircleCount)
        : null;
    // Mono End

    /// <summary>
    /// Sets the base lighting seen by the night vision.
    /// </summary>
    /// <remarks>
    /// This value combines with <see cref="Amplification"/> to create the brightness of the scene. Increasing the
    /// magnitude of this color will result in a brighter scene. Amplification increases that further.
    /// </remarks>
    public Color LightingColor { get; private set; }

    /// <summary>
    /// Sets the phosphor color of the night vision. This will be the color seen by the user.
    /// </summary>
    public Color PhosphorColor { get; private set; }

    /// <summary>
    /// If the goggle shader should be rendered.
    /// </summary>
    public bool GogglesEnabled { get; private set; }

    /// <summary>
    /// Radius of each circle in the goggle overlay, in pixels.
    /// </summary>
    public float ViewCircleRadius { get; private set; }

    /// <summary>
    /// Center-to-center spacing of circles.
    /// </summary>
    public float ViewCircleSpacing { get; private set; }

    /// <summary>
    /// Number of circles to render. Odd numbers will place a circle in the center.
    /// </summary>
    public int ViewCircleCount { get; private set; }

    /// <summary>
    /// Amplification of the ambient light by the nightvision shader.
    /// </summary>
    /// <remarks>
    /// This value is responsible for ensuring that ambient light blows out the night vision.
    /// </remarks>
    public float Amplification { get; private set; }

    /// <summary>
    /// The space where the night vision fake light is added.
    /// </summary>
    public const OverlaySpace LightSpace = OverlaySpace.BeforeLighting;

    /// <summary>
    /// The space where the goggle shader is applied.
    /// </summary>
    public const OverlaySpace ShaderSpace = OverlaySpace.WorldSpaceBelowFOV;

    /// <summary>
    /// Overlay spaces used by the shader.
    /// </summary>
    public override OverlaySpace Space => LightSpace | ShaderSpace;

    public NightVisionOverlay()
    {
        IoCManager.InjectDependencies(this);
        _nightVisionShader = _prototypeManager.Index(Shader).InstanceUnique();
        _nightVisionLightShader = _prototypeManager.Index(LightShader).InstanceUnique(); // Mono
        ZIndex = int.MaxValue; // Mono
    }

    public void SetParameters(
        Color lightingColor,
        Color phosphorColor,
        bool gogglesEnabled,
        float viewCircleRadius,
        float viewCircleSpacing,
        int viewCircleCount,
        float amplification)
    {
        LightingColor     = lightingColor;
        PhosphorColor     = phosphorColor;
        GogglesEnabled    = gogglesEnabled;
        ViewCircleRadius  = viewCircleRadius;
        ViewCircleSpacing = viewCircleSpacing;
        ViewCircleCount   = viewCircleCount;
        Amplification     = amplification;
    }

    // Mono Start
    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        RequestScreenTexture = args.Space == ShaderSpace;
        return !RequestScreenTexture || Aperture != null;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var aperture = Aperture;
        // Mono End

        switch (args.Space)
        {
            // Add light to the scene even if it's completely dark
            case LightSpace:
                // Mono Start
                if (aperture is { } lightAperture)
                {
                    _nightVisionLightShader.SetParameter("VIEW_SIZE", (Vector2) args.Viewport.Size);
                    _nightVisionLightShader.SetParameter("VIEW_RADIUS", lightAperture.Radius);
                    _nightVisionLightShader.SetParameter("SPACING", lightAperture.Spacing);
                    _nightVisionLightShader.SetParameter("CIRCLE_COUNT", lightAperture.Count);
                    handle.UseShader(_nightVisionLightShader);
                }
                // Mono End
                handle.DrawRect(args.WorldBounds, LightingColor);
                handle.UseShader(null); // Mono
                break;

            // Draw the goggle overlays (if enabled)
            case ShaderSpace:
                // Mono Start
                if (aperture is not { } nightAperture || ScreenTexture is not { } screenTexture)
                    break;

                var thermalRadius = 0f;
                var thermalOpacity = 0f;
                var height = args.Viewport.Size.Y;
                if (OverlayManager.TryGetOverlay<ThermalVisionOverlay>(out var thermal) &&
                    thermal.TryGetGoggleMask(out var thermalAperture, out var opacity) &&
                    thermalAperture.Width(height) > nightAperture.Width(height))
                {
                    thermalRadius = thermalAperture.Radius;
                    thermalOpacity = opacity;
                }

                _nightVisionShader.SetParameter("SCOPE", thermal?.ScopeBounds(args.Viewport) ?? Vector4.Zero);
                _nightVisionShader.SetParameter("THERMAL_RADIUS", thermalRadius);
                _nightVisionShader.SetParameter("THERMAL_OPACITY", thermalOpacity);
                _nightVisionShader.SetParameter("SCREEN_TEXTURE", screenTexture);
                // Mono End
                _nightVisionShader.SetParameter("VIEW_RADIUS", ViewCircleRadius);
                _nightVisionShader.SetParameter("CIRCLE_COUNT", ViewCircleCount);
                _nightVisionShader.SetParameter("BASE_COLOR", new Vector3(PhosphorColor.R, PhosphorColor.G, PhosphorColor.B));
                _nightVisionShader.SetParameter("AMPLIFICATION", Amplification);
                _nightVisionShader.SetParameter("SPACING", ViewCircleSpacing);

                // Adjusting these weights is somewhat tricky.
                // The offset controls the amount of spacing (in px) of the sample - going further out will result in more blur
                // but also artifacting as you're losing information.
                _nightVisionShader.SetParameter("BLUR_OFFSET", [0.0f, 1.3846153846f, 3.2307692308f]);

                // Adjusting the weights towards the outside will increase the blurring effect, but will also cause artifacts.
                // weight[0] + 2*weight[1] + 2*weight[2] must equal one.
                // Set weight[0] to 1 and others to zero to remove the blur entirely.
                _nightVisionShader.SetParameter("BLUR_WEIGHT", [0.2270270270f, 0.3162162162f, 0.0702702703f]);

                handle.UseShader(_nightVisionShader);
                handle.DrawRect(args.WorldBounds, Color.White);
                handle.UseShader(null);
                break;
        }
    }
}
