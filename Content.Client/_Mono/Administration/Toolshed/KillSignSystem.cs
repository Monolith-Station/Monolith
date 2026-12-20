using Content.Client.Administration.Components;
using Content.Shared.Administration.Components;
using Robust.Client.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Utility;

namespace Content.Client.Administration.Systems;

public sealed partial class KillSignSystem
{
    [Dependency] private SpriteSystem _sprites = default!;

    private void OnSignState(Entity<KillSignComponent> ent, ref ComponentHandleState args)
    {
        if (args.Current is not KillSignState state || state.Sign == ent.Comp.Sign || state.Sign > KillSignType.W)
            return;

        ent.Comp.Sign = state.Sign;
        if (TryComp<SpriteComponent>(ent, out var sprite) &&
            _sprites.LayerMapTryGet((ent.Owner, sprite), KillSignKey.Key, out var layer, false))
            _sprites.LayerSetSprite((ent.Owner, sprite), layer, GetSignSprite(state.Sign));
    }

    private static SpriteSpecifier.Rsi GetSignSprite(KillSignType sign)
    {
        if (sign == KillSignType.Kill)
            return new SpriteSpecifier.Rsi(new ResPath("Objects/Misc/killsign.rsi"), "sign");

        var path = sign <= KillSignType.Stinky
            ? "_Mono/Objects/Misc/killsign.rsi"
            : "_Mono/Objects/Misc/starlight-killsign.rsi";
        return new SpriteSpecifier.Rsi(new ResPath(path), sign.ToString().ToLowerInvariant());
    }
}
