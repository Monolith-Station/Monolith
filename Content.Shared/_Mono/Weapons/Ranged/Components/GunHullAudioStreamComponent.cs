using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Weapons.Ranged.Components;

/// Used for audio entities - don't put this on the gun!
[RegisterComponent, NetworkedComponent]
public sealed partial class GunHullAudioStreamComponent : Component;
