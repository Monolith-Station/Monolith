using Content.Shared._Mono.Company;
using Content.Shared.Shuttles.Components;
using JetBrains.Annotations;

namespace Content.Shared.Shuttles.Systems;

public abstract partial class SharedShuttleSystem
{
    /*
     * Handles the label visibility on radar controls. This can be hiding the label or applying other effects.
     */

    protected virtual void UpdateIFFInterfaces(EntityUid gridUid, IFFComponent component) {}

    public Color GetIFFColor(EntityUid gridUid, bool self = false, IFFComponent? component = null)
    {
        if (self)
        {
            return IFFComponent.SelfColor;
        }

        // Mono Start
        if (_outpostQuery.TryGetComponent(gridUid, out var outpost) &&
            outpost.Owner is { } owner && ProtoMan.TryIndex(owner, out var company))
            return company.Color;
        // Mono End

        if (!Resolve(gridUid, ref component, false))
        {
            return IFFComponent.IFFColor;
        }

        return component.Color;
    }

    public string? GetIFFLabel(EntityUid gridUid, bool self = false, IFFComponent? component = null) // Mono
    {
        var entName = MetaData(gridUid).EntityName;

        if (self)
        {
            return entName;
        }

        if (Resolve(gridUid, ref component, false) && (component.Flags & (IFFFlags.HideLabel | IFFFlags.Hide)) != 0x0)
        {
            return null;
        }

        // Get the company information if available
        // Don't include "None" companies in the IFF label
        var companyName = TryComp<CompanyComponent>(gridUid, out var companyComp) &&
                          companyComp.CompanyName.Id is not (null or "None") &&
                          ProtoMan.TryIndex(companyComp.CompanyName, out var prototype)
            ? prototype.Name
            : Loc.GetString("shuttle-console-company-unknown");

        var labelText = string.IsNullOrEmpty(entName) ? Loc.GetString("shuttle-console-unknown") : entName;

        // Return a formatted label that the client can parse properly
        return $"{labelText}\n{companyName}";
    }

    /// <summary>
    /// Sets the color for this grid to appear as on radar.
    /// </summary>
    [PublicAPI]
    public void SetIFFColor(EntityUid gridUid, Color color, IFFComponent? component = null)
    {
        component ??= EnsureComp<IFFComponent>(gridUid);

        if (component.ReadOnly) // Frontier: POI IFF protection
            return; // Frontier: POI IFF protection

        if (component.Color.Equals(color))
            return;

        component.Color = color;
        Dirty(gridUid, component);
        UpdateIFFInterfaces(gridUid, component);
    }

    [PublicAPI]
    public void AddIFFFlag(EntityUid gridUid, IFFFlags flags, IFFComponent? component = null, bool ignoreReadOnly = false) // allow special cases to bypass read-only
    {
        component ??= EnsureComp<IFFComponent>(gridUid);

        if (component.ReadOnly && !ignoreReadOnly) // Frontier: POI IFF protection // Mono: ability to bypass it via code
            return; // Frontier: POI IFF protection

        if ((component.Flags & flags) == flags)
            return;

        component.Flags |= flags;
        Dirty(gridUid, component);
        UpdateIFFInterfaces(gridUid, component);
    }

    [PublicAPI]
    public void RemoveIFFFlag(EntityUid gridUid, IFFFlags flags, IFFComponent? component = null, bool ignoreReadOnly = false) // Mono: allow special cases to bypass protection
    {
        if (!Resolve(gridUid, ref component, false))
            return;

        if (component.ReadOnly && !ignoreReadOnly) // Frontier: POI IFF protection // Mono: allow special cases to bypass protection
            return; // Frontier: POI IFF protection

        if ((component.Flags & flags) == 0x0)
            return;

        component.Flags &= ~flags;
        Dirty(gridUid, component);
        UpdateIFFInterfaces(gridUid, component);
    }

    // Frontier: POI IFF protection
    [PublicAPI]
    public void SetIFFReadOnly(EntityUid gridUid, bool readOnly, IFFComponent? component = null)
    {
        if (!Resolve(gridUid, ref component, false))
            return;

        if (component.ReadOnly == readOnly)
            return;

        component.ReadOnly = readOnly;
    }
    // End Frontier
}
