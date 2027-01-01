using Robust.Shared.Configuration;

namespace Content.Client._Mono.Explosion;

[CVarDefs]
public static class ExplosionCVars
{
    public static CVarDef<bool> ClassicGraphics { get; } =
        CVarDef.Create("mono.explosion.classic_graphics", false, CVar.ARCHIVE | CVar.CLIENTONLY);
}
