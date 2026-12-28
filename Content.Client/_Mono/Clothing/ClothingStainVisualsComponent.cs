using Content.Shared._Mono.Clothing;
using Robust.Client.Graphics;

namespace Content.Client._Mono.Clothing;

[RegisterComponent]
public sealed partial class ClothingStainVisualsComponent : Component
{
    public ClothingStain Stain;
    public ShaderInstance Shader = default!;
    public Color Pigment => new(Stain.Red, Stain.Green, Stain.Blue, Stain.Amount);
}
