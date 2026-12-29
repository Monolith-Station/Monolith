using System.Diagnostics.CodeAnalysis;
using Content.Shared.Hands.Components;

namespace Content.Client.Hands.Systems;

public sealed partial class HandsSystem
{
    internal bool TryGetHeldVisualLayers(EntityUid holder, string handId, [NotNullWhen(true)] out HashSet<string>? keys)
    {
        keys = null;
        return TryComp<HandsComponent>(holder, out var hands) &&
               hands.Hands.TryGetValue(handId, out var hand) &&
               hands.RevealedLayers.TryGetValue(hand.Location, out keys);
    }
}
