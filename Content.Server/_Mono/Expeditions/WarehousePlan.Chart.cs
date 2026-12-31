using Content.Shared._Mono.Expeditions;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    public DistrictChart? Chart;

    private void Cover(Box2i bounds, DistrictPlace place = DistrictPlace.Building)
    {
        Roofs.Add(bounds);
        Chart?.Lots.Add(new DistrictLot(bounds, place));
    }

    private void Route(Vector2i from, Vector2i to, bool path = false)
    {
        if (Chart == null || from == to)
            return;

        var points = path ? Chart.Paths : Chart.Streets;
        points.Add(from);
        points.Add(to);
    }

    private static DistrictPlace Business(Tenant tenant) => tenant switch
    {
        Tenant.Flat or Tenant.Studio => DistrictPlace.Housing,
        Tenant.Office => DistrictPlace.Office,
        Tenant.Grocer => DistrictPlace.Grocer,
        Tenant.Cafe => DistrictPlace.Cafe,
        Tenant.Tailor => DistrictPlace.Tailor,
        Tenant.Garage => DistrictPlace.Garage,
        Tenant.Bookshop => DistrictPlace.Bookshop,
        Tenant.Workshop => DistrictPlace.Workshop,
        Tenant.Diner => DistrictPlace.Diner,
        Tenant.PostOffice => DistrictPlace.PostOffice,
        Tenant.Classroom => DistrictPlace.Classroom,
        Tenant.Florist => DistrictPlace.Florist,
        Tenant.Arcade => DistrictPlace.Arcade,
        Tenant.Pub => DistrictPlace.Pub,
        Tenant.Practice => DistrictPlace.Practice,
        Tenant.Surplus => DistrictPlace.Surplus,
        Tenant.Research => DistrictPlace.Laboratory,
        _ => DistrictPlace.Building,
    };
}
