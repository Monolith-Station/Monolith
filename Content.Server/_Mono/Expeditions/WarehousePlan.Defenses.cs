using Content.Server.Salvage;
using Content.Shared._Mono.Expeditions;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    public void ApplyDefenses(DistrictContract contract, FreightDistrictDunGen district, DistrictRisks settings)
    {
        var blackout = (contract.Risks & DistrictRisk.Blackout) != 0;
        var fortified = (contract.Risks & DistrictRisk.Fortified) != 0;
        if ((!blackout && !fortified) || Chart == null)
            return;

        var bounds = Chart.Lots.Find(lot => lot.Bounds.ContainsTile(contract.Tile)).Bounds;
        for (var i = Contents.Count - 1; i >= 0; i--)
        {
            var (tile, item, angle) = Contents[i];
            if (!bounds.ContainsTile(tile))
                continue;
            if (blackout && (item == style.Lamp || item == district.WarmLamp))
            {
                Contents.RemoveAt(i);
                continue;
            }
            if (!fortified)
                continue;
            if (item == district.GlassDoor || item == style.OfficeDoor)
                Contents[i] = (tile, style.WorkshopDoor, angle);
            else if (item == style.OpenShutter)
                Contents[i] = (tile, style.Shutter, angle);
            else if (item == style.Window && Fixtures.GetValueOrDefault(tile) == style.Grille)
            {
                Fixtures[tile] = settings.Barricade;
                Contents.RemoveAt(i);
            }
        }
    }
}
