// SPDX-FileCopyrightText: 2025 BombasterDS <deniskaporoshok@gmail.com>
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared.FixedPoint;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.Shared._Goob.Footprints;

// Mono Start - Goobstation #2389, Corvax Next #205 and #266 by ProtoFN (FireNameFN)
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class FootprintComponent : Component
{
    public const string SolutionName = "print";

    [DataField(required: true)]
    public SpriteSpecifier.Rsi Foot = default!;

    [DataField(required: true)]
    public SpriteSpecifier.Rsi Body = default!;

    [DataField(required: true)]
    public int MaxLayers;

    [DataField(required: true)]
    public float Opacity;

    public FixedPoint2? OriginalCapacity;

    [AutoNetworkedField]
    public List<Footprint> Footprints = new();
}

[Serializable, NetSerializable]
public record struct Footprint(Vector2 Offset, Angle Rotation, Color Color, bool Standing);
// Mono End
