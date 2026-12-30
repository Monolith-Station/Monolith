using Content.Server.Research.Disk;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Research.PointDiskPrinter.Components;

[RegisterComponent]
public sealed partial class PointDiskConsoleComponent : Component
{
    [DataField(required: true)]
    public int MaxPoints;

    [DataField(required: true)]
    public EntProtoId<ResearchDiskComponent> DiskPrototype;

    /// <summary>Keep the original disks and their fabrication tags at these amounts.</summary>
    [DataField]
    public Dictionary<int, EntProtoId<ResearchDiskComponent>> FixedDisks = new();

    /// <summary>
    /// How long it takes to print a research point disk.
    /// </summary>
    [DataField("printDuration"), ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan PrintDuration = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The sound made when printing occurs
    /// </summary>
    [DataField("printSound")]
    public SoundSpecifier PrintSound = new SoundPathSpecifier("/Audio/Machines/printer.ogg");
}
