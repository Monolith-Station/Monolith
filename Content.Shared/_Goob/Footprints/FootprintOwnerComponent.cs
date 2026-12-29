// SPDX-FileCopyrightText: 2025 BombasterDS <deniskaporoshok@gmail.com>
// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Chemistry.Components;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;

namespace Content.Shared._Goob.Footprints;

// Mono - Goobstation #2389, Corvax Next #205 and #266 by ProtoFN (FireNameFN)
[RegisterComponent]
public sealed partial class FootprintOwnerComponent : Component
{
    [DataField(required: true)]
    public EntProtoId FootprintPrototype;

    /// <summary>
    /// Determines minimum amount of solution you have to step into for footprints to be created.
    /// </summary>
    [DataField(required: true)]
    public FixedPoint2 MinimumPuddleSize;

    [DataField(required: true)]
    public FixedPoint2 MaxFootVolume;

    [DataField(required: true)]
    public FixedPoint2 MaxBodyVolume;

    [DataField(required: true)]
    public FixedPoint2 MinFootprintVolume;

    [DataField(required: true)]
    public FixedPoint2 MaxFootprintVolume;

    [DataField(required: true)]
    public FixedPoint2 MinBodyprintVolume;

    [DataField(required: true)]
    public FixedPoint2 MaxBodyprintVolume;

    [DataField(required: true)]
    public float FootDistance;

    [DataField(required: true)]
    public float BodyDistance;

    [DataField(required: true)]
    public float MaxMoveDistance;

    [DataField(required: true)]
    public float NextFootOffset;

    public float Distance;
    public Solution? Carried;
}
