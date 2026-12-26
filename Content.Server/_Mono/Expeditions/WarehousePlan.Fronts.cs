using Content.Shared._Mono.Expeditions;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Shopfront(FreightDistrictDunGen district, DungeonRoom room, Vector2i center, Vector2i side,
        Vector2i back, int width, int depth, Tenant tenant, bool left, bool right, int markingStart)
    {
        var span = width - 1;
        var flat = tenant is Tenant.Flat or Tenant.Studio;
        var garage = tenant == Tenant.Garage;
        var workshop = tenant == Tenant.Workshop;
        var front = center - back * depth;
        Vector2i AtFront(int x, int inset = 0) => front + side * x + back * inset;
        Vector2i Tile(int x, int inset = 0) => origin + AtFront(x, inset);
        Angle Facing(Vector2i dir) => Angle.FromDegrees(dir.X != 0 ? 90 * dir.X : dir.Y > 0 ? 180 : 0);

        var street = true;
        for (var x = -span; x <= span; x++)
        {
            var walk = Tile(x, -2);
            if (Floors.GetValueOrDefault(walk) == style.Hardstand && !Fixtures.ContainsKey(walk) &&
                !Dungeon.CorridorExteriorTiles.Contains(walk))
                continue;

            street = false;
            break;
        }

        var waitingBench = tenant is Tenant.Bookshop or Tenant.Classroom or Tenant.Practice or Tenant.Arcade;
        var display = tenant is Tenant.Bookshop or Tenant.Cafe or Tenant.Diner or Tenant.Florist or
            Tenant.Grocer or Tenant.Pub or Tenant.Arcade or Tenant.Tailor or Tenant.Surplus or Tenant.Research;
        var panes = display ? random.Next(2, width) : 1;
        if (street && waitingBench)
            panes++;
        var flank = 0;
        if (!garage && depth >= 4 && (left || right))
            flank = !left || right && random.Next(2) == 0 ? 1 : -1;
        var sidePanes = flank == 0 ? 0 : 2;
        var recess = tenant switch
        {
            Tenant.PostOffice or Tenant.Classroom or Tenant.Arcade => -span,
            Tenant.Cafe when street && span >= 4 => span,
            Tenant.Bookshop or Tenant.Grocer when street && span >= 5 => span - 2,
            Tenant.Office or Tenant.Tailor or Tenant.Pub => -3,
            _ => 0,
        };
        var first = tenant switch
        {
            Tenant.Garage => -3,
            Tenant.Grocer or Tenant.Arcade => -Math.Min(4, span - 1),
            Tenant.Diner or Tenant.Bookshop or Tenant.Tailor or Tenant.Office => -Math.Min(3, span - 1),
            _ => -2,
        };
        if (recess != 0 || !garage && first < -2)
        {
            for (var i = _roomStart; i < Contents.Count; i++)
                room.Tiles.Remove(Contents[i].Tile);
            for (var i = markingStart; i < Markings.Count; i++)
                room.Tiles.Remove(Markings[i].Tile);
        }

        bool Clear(int x, int inset) => room.Tiles.Contains(Tile(x, inset));
        bool SetBack(int direction, int end)
        {
            var returns = end == span ? 1 : 2;
            if (panes + sidePanes < returns + (display ? 2 : 1))
                return false;

            var jamb = Math.Min(end + 1, span);
            for (var x = 1; x <= jamb; x++)
            {
                if (!Clear(x * direction, 1))
                    return false;
            }
            var bypass = jamb < span ? jamb + 1 : Math.Max(3, span - 1);
            for (var x = 0; x <= bypass; x++)
            {
                if (!Clear(x * direction, 2))
                    return false;
            }

            var wall = Fixtures[Tile(0)];
            var deck = tenant is Tenant.Cafe or Tenant.Bookshop ? district.Boards : district.Concourse;
            for (var x = 1; x <= jamb; x++)
            {
                var inner = AtFront(x * direction, 1);
                Place(room, inner.X, inner.Y, wall);
                if (x == 1 || x > end)
                    continue;

                var porch = Tile(x * direction);
                Fixtures.Remove(porch);
                room.Exterior.Remove(porch);
                Floors[porch] = deck;
            }
            panes -= Math.Max(0, returns - sidePanes);
            sidePanes = Math.Max(0, sidePanes - returns);
            return true;
        }

        if (recess != 0 && !SetBack(Math.Sign(recess), Math.Abs(recess)))
            recess = 0;
        if (recess < 0)
            first = recess <= -6 ? -4 : -3;
        else if (!garage && first < -2 && (!Clear(first, 1) || !Clear(first + 1, 1) ||
                 !Clear(first, 2) || !Clear(first + 1, 2)))
            first = -2;

        var last = garage ? -1 : flat ? first : first + 1;
        if (!garage && !flat)
        {
            var door = workshop ? style.WorkshopDoor : district.GlassDoor;
            var angle = back.X == 0 ? Angle.Zero : Angle.FromDegrees(90);
            for (var x = first; x <= last; x++)
            {
                var t = AtFront(x, recess < 0 ? 1 : 0);
                Opening(room, t.X, t.Y, back.X, back.Y);
                Floors[origin + t] = workshop ? style.Plate : district.Border;
                Contents.Add((origin + t, door, angle));
                if (street && recess < 0)
                    Markings.Add((Tile(x, -1), district.Threshold, Facing(-back)));
                if (recess >= 0 && tenant is Tenant.Practice or Tenant.Office or Tenant.Research or Tenant.Classroom)
                    Floors[origin + t + back] = district.Concourse;
            }
        }

        var bay = tenant switch
        {
            Tenant.Diner or Tenant.Florist or Tenant.Grocer or Tenant.Bookshop => span - 1,
            Tenant.Cafe => Math.Min(3, span - 1),
            Tenant.Pub or Tenant.Classroom or Tenant.Office or Tenant.Practice or Tenant.Research => width / 2,
            Tenant.Studio => 1,
            _ => 2,
        };
        if (recess > 0 && tenant != Tenant.Cafe)
            bay = (recess + 2) / 2;
        if (street)
        {
            var landing = recess < 0 ? recess : first;
            var end = recess < 0 ? -2 : last;
            if (recess == 0 && tenant is Tenant.Classroom or Tenant.Practice or Tenant.PostOffice)
            {
                landing--;
                end = 0;
            }
            for (var x = landing; x <= end; x++)
                Floors[Tile(x, -1)] = style.Hardstand;
            if (flat || tenant == Tenant.Florist && span >= 4)
            {
                var garden = flat ? span : bay - 1;
                for (var x = 1; x <= garden; x++)
                    Floors[Tile(x, -1)] = district.Lawn;
            }

            void Put(int x, EntProtoId fixture, EntProtoId? top = null, int row = -1)
            {
                var t = AtFront(x, row);
                Place(room, t.X, t.Y, fixture);
                if (top is { } item)
                    Add(t.X, t.Y, item);
            }

            void Seat(int x, int row, EntProtoId item, Vector2i facing)
            {
                var tile = Tile(x, row);
                Dungeon.CorridorExteriorTiles.Add(tile);
                Contents.Add((tile, item, Facing(facing)));
            }

            var row = recess > 0 ? 0 : -1;
            if (tenant is Tenant.Cafe or Tenant.Diner or Tenant.Pub)
            {
                Put(bay, style.FoldingTable, tenant == Tenant.Pub ? district.Barware : Pick(style.Drinks), row);
                if (recess > 0)
                    Seat(bay, -1, district.Chair, back);
                else
                    Seat(bay - 1, row, district.Chair, side);
                Seat(bay + 1, row, district.Chair, -side);
                if (width > 5)
                    Put(tenant == Tenant.Cafe ? -3 : -4, Pick(style.Plants));
            }
            else if (tenant == Tenant.Florist)
            {
                Put(-3, Pick(style.Plants));
                Put(bay, style.FoldingTable, district.GardenSupplies);
                if (width > 5)
                    Put(span, Pick(style.Plants));
            }
            else if (tenant == Tenant.Grocer)
            {
                Put(span, Pick(style.Plants));
                Put(bay, style.FoldingTable, district.Groceries, row);
                if (width > 5)
                    Put(bay + (recess > 0 ? 1 : -1), Pick(style.Crates), row: row);
            }
            else if (garage || workshop || tenant is Tenant.PostOffice or Tenant.Surplus)
            {
                Put(span, tenant == Tenant.PostOffice ? Pick(style.Crates) : style.TrashCart);
                if (width > 4)
                    Put(span - 1, style.Pallet, tenant == Tenant.PostOffice ? district.Parcels : Pick(style.Parts));
            }
            else if (waitingBench)
                Seat(bay, row, district.ParkBench, -back);
            else if (random.Next(2) == 0)
                Put(flat ? -span : span, Pick(style.Plants));
        }

        void Pane(int x, int inset)
        {
            var t = AtFront(x, inset);
            Window(t.X, t.Y);
        }

        var turn = right && recess <= 0 && panes + sidePanes >= 3 &&
            (tenant is Tenant.Diner or Tenant.Florist || flank > 0 && tenant is (Tenant.Grocer or Tenant.Tailor));
        if (turn)
        {
            Pane(width, 0);
            Pane(width, 1);
            panes -= 2 - sidePanes;
        }
        else if (sidePanes > 0)
        {
            if (panes == 1 && tenant is Tenant.Studio or Tenant.Office or Tenant.PostOffice or Tenant.Workshop)
            {
                panes++;
                sidePanes--;
            }
            var start = random.Next(2, 2 * depth - 2);
            for (var i = 0; i < sidePanes; i++)
                Pane(flank * width, start + i);
        }

        var spare = span + first - 1;
        if (spare > 0 && tenant is not (Tenant.Surplus or Tenant.Research) &&
            (panes >= 3 || panes == 2 && recess == -span))
        {
            var lights = Math.Min(spare, panes >= 4 ? 2 : 1);
            for (var i = 0; i < lights; i++)
                Pane(i - span, recess == -span ? 1 : 0);
            panes -= lights;
        }

        var low = recess > 0 ? 2 : 1;
        var high = recess > 0 ? recess : span;
        var paired = tenant is Tenant.Classroom or Tenant.Office or Tenant.PostOffice or Tenant.Pub or Tenant.Surplus;
        var pier = high - low >= 2 && (panes >= 4 || paired && panes >= 2) ? 1 : 0;
        var glass = Math.Min(panes, high - low + 1 - pier);
        var outer = high - glass - pier + 1;
        var endBay = recess == 0 && tenant is Tenant.Diner or Tenant.Florist or Tenant.Grocer or Tenant.Bookshop;
        var group = turn || endBay ? outer : Math.Clamp(bay - glass / 2, low, outer);
        for (var i = 0; i < glass; i++)
            Pane(group + i + (i < glass / 2 ? 0 : pier), recess > 0 ? 1 : 0);
    }
}
