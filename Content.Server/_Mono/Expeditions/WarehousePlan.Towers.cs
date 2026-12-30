using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void BuildTower(Storeys plan, FreightDistrictDunGen district, DistrictLevels settings, DistrictChart chart,
        Landing site, bool civic, Random rng)
    {
        var (box, place) = chart.Lots[site.Lot];
        var w = box.Width - 1;
        var h = box.Height - 1;
        var start = new Vector2i(site.X > 0 ? box.Left : box.Right - 1, site.Y > 0 ? box.Bottom : box.Top - 1);
        Vector2i Tile(int x, int y) => start + new Vector2i(x * site.X, y * site.Y);
        var sx = Math.Abs(site.Tile.X - start.X);
        var sy = Math.Abs(site.Tile.Y - start.Y);
        var rise = -site.Front * site.Y;
        var pier = sx <= 2 ? sx + 1 : sx - 1;
        var wall = LotWall(start);
        var flats = place == DistrictPlace.Housing;
        var files = civic || place is DistrictPlace.Bookshop or DistrictPlace.PostOffice;
        var roof = civic ? 3 : 2;
        var deck = plan.Street;
        var north = Angle.FromDegrees(site.Y > 0 ? 180 : 0);
        var south = Angle.FromDegrees(site.Y > 0 ? 0 : 180);
        var east = Angle.FromDegrees(90 * site.X);
        var west = -east;
        EntProtoId Pick(List<EntProtoId> items) => items[rng.Next(items.Count)];
        void Put(int x, int y, EntProtoId prototype, Angle rotation = default) =>
            deck.Objects.Add((Tile(x, y), prototype, rotation));

        void Desk(int x, int y, int facing)
        {
            var desk = Pick(style.Desks);
            Put(x, y, desk);
            Put(x + 1, y, desk);
            Put(x, y, style.Monitor, facing > 0 ? north : south);
            Put(x + 1, y, Pick(style.OfficeClutter));
            Put(x, y + facing, Pick(style.Chairs), facing > 0 ? south : north);
        }

        void Stairwell(int direction)
        {
            var landing = sy + direction;
            for (var x = pier - 1; x <= pier + 1; x++)
            {
                Put(x, sy - direction, wall);
                deck.Floors[Tile(x, landing)] = style.Plate;
            }
            Put(pier, sy, wall);
            if (pier == 2)
                Put(4, sy, settings.Handrail, west);
            else
                Put(1, sy, settings.Handrail, east);
            Put(1, landing, district.WarmLamp, east);
        }

        void Lobby(bool records)
        {
            Put(1, h - 1, Pick(style.Plants));
            Put(4, h - 1, records ? district.CoatRack : district.Water);
            Put(1, h - 3, style.Lamp, east);
            if (records)
            {
                Desk(2, h - 1, -1);
                Put(1, h - 4, district.Armchair, east);
                Put(4, h - 3, Pick(style.Filing));
            }
            else
            {
                Put(2, h - 2, district.ParlorTable);
                Put(2, h - 2, Pick(style.Drinks));
                Put(2, h - 1, district.Armchair, south);
                Put(3, h - 2, district.LoungeChair, west);
                Put(1, h - 4, district.CoatRack);
            }
            var lobby = h - 5;
            for (var x = 1; x <= 4; x++)
            for (var y = lobby + 1; y < h; y++)
                deck.Floors[Tile(x, y)] = records ? district.Reception : district.Lounge;

            if (h < 12)
                return;

            for (var x = 1; x <= 4; x++)
                Put(x, lobby, x == 3 ? district.GlassDoor : wall);
            Put(1, lobby - 1, district.WarmLamp, south);
            if (h >= 14)
            {
                Put(1, lobby - 2, district.BenchLeft);
                Put(2, lobby - 2, district.BenchRight);
                Put(1, lobby - 3, style.EndTable);
                Put(1, lobby - 3, Pick(style.OfficeClutter));
                Put(4, lobby - 2, Pick(style.Plants));
            }
        }

        void Archive(int back)
        {
            var entry = pier == 3 && back == 4 ? 5 : 4;
            var sideOffice = w >= 15;
            var reading = h >= 15;
            var right = w - (sideOffice ? 6 : 2);
            var top = h - (reading ? 6 : 2);
            var stacks = right >= 10 && top >= 8;
            for (var x = 5; x <= right; x++)
            for (var y = 2; y <= top; y++)
            {
                deck.Floors[Tile(x, y)] = district.Study;
                if (x != 5 && x != right && y != 2 && y != top)
                    continue;
                if (x == 5 && y == entry || x == right && y == top - 1)
                    Put(x, y, district.GlassDoor, east);
                else
                    Put(x, y, stacks && x == 6 && y == 2 ? style.OfficeDoor : wall);
            }
            for (var x = 5; x <= right + 1; x++)
                deck.Floors[Tile(x, 1)] = district.Boards;
            for (var y = 2; y < top - 2; y++)
                deck.Floors[Tile(right + 1, y)] = district.Boards;
            Put(right + 1, top - 2, style.OfficeDoor);
            var sign = entry == 5 ? 4 : 5;
            Put(5, sign, district.LibrarySign, west);
            Put(6, sign, district.WarmLamp, east);
            Put(right - 1, 1, style.Lamp, north);
            Put(right + 1, 3, style.Lamp, east);
            Put(right - 1, top + 1, district.WarmLamp, north);
            for (var x = 6; x < right; x++)
            {
                if (!stacks || x != 6 && (x != 8 || right < 11))
                    Put(x, 3, Pick(style.Filing));
                if (x < right - 1 && (!stacks || x != 8))
                    Put(x, top - 1, district.DisplayShelf);
            }
            if (stacks)
            {
                for (var y = 5; y <= top - 2; y++)
                    Put(7, y, y == 5 ? district.Bookshelf : district.DisplayShelf);
                if (right >= 11)
                {
                    for (var y = 4; y <= top - 3; y++)
                        Put(9, y, y == top - 3 ? district.Bookshelf : district.DisplayShelf);
                }
            }
            if (right > 9)
                Put(right - 1, top - 3, style.Lamp, west);
            if (reading)
            {
                var end = sideOffice ? w - 5 : w - 1;
                for (var x = 5; x <= end; x++)
                {
                    Put(x, h - 4, x == 7 ? style.OfficeDoor : wall);
                    for (var y = h - 3; y < h; y++)
                        deck.Floors[Tile(x, y)] = district.ReadingRoom;
                }
                Put(5, h - 3, wall);
                Put(5, h - 2, district.GlassDoor, east);
                Put(5, h - 1, wall);
                Put(6, h - 1, district.Bookshelf);
                Put(6, h - 3, district.WarmLamp, north);
                Put(end, h - 1, district.Bookshelf);
                Put(end - 1, h - 2, district.ParlorTable);
                Put(end - 1, h - 2, Pick(style.OfficeClutter));
                Put(end, h - 2, district.Armchair, west);
                if (end >= 12)
                {
                    Put(9, h - 1, district.DisplayShelf);
                    Put(10, h - 1, district.DisplayShelf);
                }
            }
            if (!sideOffice)
                return;
            var cut = h / 2;
            for (var y = 1; y < h; y++)
            {
                var door = y == 3 || y == h - 3;
                Put(w - 4, y, door ? style.OfficeDoor : wall, door ? east : Angle.Zero);
                for (var x = w - 3; x < w; x++)
                {
                    deck.Floors[Tile(x, y)] = y < cut ? district.Boards : district.Lounge;
                    if (y == cut)
                        Put(x, y, x == w - 2 ? district.GlassDoor : wall);
                }
            }
            Desk(w - 3, 1, 1);
            Put(w - 1, 1, Pick(style.Filing));
            Put(w - 1, 3, style.Lamp, west);
            Put(w - 1, h - 1, Pick(style.Plants));
            Put(w - 2, h - 1, district.Bookshelf);
            Put(w - 3, h - 2, district.WarmLamp, east);
            Put(w - 1, h - 2, district.LoungeChair, west);
            Put(w - 1, cut + 1, district.Water);
        }

        void Suites(int back)
        {
            var cornerEntry = pier == 3 && back == 5 - sy;
            var entry = cornerEntry ? 1 : 5 - sy;
            var cabinet = cornerEntry ? 3 : 1;
            var split = h / 2 + rng.Next(-1, 2);
            split = Math.Clamp(split, 4, h - 4);
            var second = w >= 15;
            var end = second ? w - 5 : w - 1;
            var washroom = flats && end >= 11;
            var meeting = !flats && end >= 10 && h - split >= 5;
            var visitors = !flats && end >= 11 && split >= 6;
            for (var y = 1; y < h; y++)
            {
                var door = y == entry || y == h - 2;
                Put(5, y, door ? style.OfficeDoor : wall, door ? east : Angle.Zero);
                for (var x = 6; x < w; x++)
                {
                    deck.Floors[Tile(x, y)] = x > end ? district.Parquet :
                        y < split ? flats ? district.Quarters : district.Lounge : district.ReadingRoom;
                    if (washroom && y < split && x <= 8)
                    {
                        deck.Floors[Tile(x, y)] = district.Kitchen;
                        if (x == 8)
                            Put(x, y, y == sy ? style.OfficeDoor : wall, y == sy ? east : Angle.Zero);
                    }
                    else if (washroom && y > split && x <= 8)
                    {
                        deck.Floors[Tile(x, y)] = district.Boards;
                        if (x == 8)
                        {
                            var link = y == h - 3;
                            Put(x, y, link ? style.OfficeDoor : wall, link ? east : Angle.Zero);
                        }
                    }
                    else if (second && x == end + 1)
                    {
                        var link = y == 3 || y == h - 3;
                        Put(x, y, link ? district.GlassDoor : wall, link ? east : Angle.Zero);
                    }
                    else if (y == split)
                        Put(x, y, x == end - 1 || second && x == w - 2 ? style.OfficeDoor : wall);
                }
            }
            Put(5, split, flats ? style.NoticeBoard : district.ReceptionSign, west);
            Put(6, cornerEntry ? 2 : sy, style.Lamp, east);
            Put(6, h - 3, district.WarmLamp, east);
            if (flats)
            {
                Put(end, 1, district.SingleBed);
                Put(end - 1, 1, district.Nightstand);
                Put(6, cabinet, washroom ? district.Sink : district.Dresser);
                if (washroom)
                {
                    Put(9, 1, district.Dresser);
                    Put(8, h - 2, style.NoticeBoard, west);
                    Put(9, h - 1, district.DisplayShelf);
                    if (h - split >= 6)
                        Put(9, h - 2, district.Armchair, north);
                }
                Put(end, h - 1, district.SingleBed);
                Put(end - 1, h - 1, district.Nightstand);
                Put(6, h - 1, district.LinenHamper);
                Put(7, h - 1, district.Dresser);
                Put(end - 1, h - 1, Pick(style.Drinks));
            }
            else
            {
                if (visitors)
                {
                    Desk(8, 3, -1);
                    Put(9, 4, district.Armchair, south);
                    Put(end, 1, district.DisplayShelf);
                    Put(end - 1, 1, district.Locker);
                }
                else
                    Desk(end - 1, 1, 1);
                if (meeting)
                {
                    for (var x = 7; x <= end - 2; x++)
                    {
                        Put(x, h - 3, district.ParlorTable);
                        if (x % 2 != 0)
                            Put(x, h - 2, Pick(style.Chairs), south);
                        else
                            Put(x, h - 4, Pick(style.Chairs), north);
                    }
                    Put(7, h - 3, Pick(style.Drinks));
                    Put(end - 2, h - 3, Pick(style.OfficeClutter));
                    Put(7, h - 1, Pick(style.Filing));
                    Put(8, h - 1, district.DisplayShelf);
                }
                else
                {
                    Put(7, h - 2, district.Counter);
                    Put(7, h - 2, Pick(style.OfficeClutter));
                    Put(7, h - 1, district.Counter);
                    Put(8, h - 2, style.Stool, west);
                }
                Put(6, cabinet, Pick(style.Filing));
                Put(6, h - 1, district.Bookshelf);
                Put(end, end == 9 ? h - 1 : h - 2, Pick(style.Filing));
                if (!second || split > 4)
                    Put(end, split - 1, Pick(style.Plants));
            }
            if (end >= 11)
            {
                if (!flats)
                    Put(end, h - 1, district.DisplayShelf);
                Put(end - 2, split + 1, district.WarmLamp, north);
                Put(7, 1, flats ? district.LinenHamper : Pick(style.Filing));
                if (!washroom)
                    Put(8, split - 1, style.Lamp, south);
            }
            if (visitors)
            {
                Put(6, split - 1, district.CoatRack);
                Put(7, split - 1, district.DisplayShelf);
            }
            else if (split >= 6)
            {
                Put(6, split - 1, district.ParlorTable);
                Put(6, split - 1, Pick(style.Drinks));
                Put(7, split - 1, district.LoungeChair, west);
            }
            if (!meeting && h - split >= 6)
            {
                Put(6, split + 1, district.Armchair, east);
                Put(7, split + 1, style.EndTable);
                Put(7, split + 1, Pick(style.OfficeClutter));
                Put(end, split + 1, Pick(style.Plants));
            }
            if (!second)
                return;
            Put(w - 1, 1, district.Pantry);
            Put(w - 2, 1, district.Counter);
            Put(w - 2, 1, Pick(style.Drinks));
            Put(w - 3, 1, district.Fridge);
            Put(w - 1, 3, district.WarmLamp, west);
            Put(w - 1, h - 1, flats ? district.Sink : district.Water);
            Put(w - 3, h - 1, flats ? district.LinenHamper : district.Locker);
            Put(w - 2, h - 1, district.Counter);
            Put(w - 2, h - 1, Pick(style.OfficeClutter));
            Put(w - 3, h - 2, style.Lamp, east);
            if (h - split > 5)
                Put(w - 1, split + 1, district.CoatRack);
        }

        void Roof(int gap, int direction)
        {
            var left = pier - 2;
            var right = pier + 2;
            var landing = sy + direction;
            var back = sy - direction;
            var end = landing + direction;
            var bottom = Math.Min(back, end);
            var top = Math.Max(back, end);
            for (var x = left; x <= right; x++)
            for (var y = bottom; y <= top; y++)
            {
                deck.Cover.Add(Tile(x, y));
                if (x == right && y == landing)
                    Put(x, y, style.WorkshopDoor, east);
                else if (x == 2 * pier - gap && y == back)
                    Put(x, y, style.OfficeDoor);
                else if (x == left || x == right || y == top || y == bottom || x == pier && y == sy)
                    Put(x, y, wall);
                else if (y == landing)
                    deck.Floors[Tile(x, y)] = style.Plate;
            }
            Put(left + 1, landing, style.Lamp, east);
            Put(right + 1, sy, style.Lamp, east);

            for (var x = 1; x < w; x++)
            {
                if (bottom > 0 || x > right)
                    Put(x, 0, settings.Handrail, south);
                Put(x, h, settings.Handrail, north);
            }
            for (var y = 1; y < h; y++)
            {
                if (left > 0 || y < bottom || y > top)
                    Put(0, y, settings.Handrail, west);
                Put(w, y, settings.Handrail, east);
            }
            void Corner(int x, int y, int dx, int dy) => Put(x, y, settings.CornerRail,
                dy * site.Y < 0 ? dx * site.X > 0 ? Angle.Zero : Angle.FromDegrees(-90) :
                dx * site.X > 0 ? Angle.FromDegrees(90) : Angle.FromDegrees(180));
            if (bottom > 0 || left > 0)
                Corner(0, 0, -1, -1);
            Corner(0, h, -1, 1);
            Corner(w, h, 1, 1);
            Corner(w, 0, 1, -1);

            for (var x = w - 3; x <= w - 1; x++)
            for (var y = 1; y <= 3; y++)
                deck.Floors[Tile(x, y)] = style.Plate;
            var screen = Math.Max(4, h / 2 - 1);
            for (var x = right + 2; x <= w - 3; x++)
            {
                if (!civic || w < 16 || x != w - 5)
                    Put(x, screen, wall);
            }
            if (w >= 13)
            {
                Put(right + 2, screen - 1, wall);
                Put(right + 3, screen - 1, style.Lamp, east);
            }
            if (h >= 13)
            {
                for (var y = screen + 1; y <= h - 5; y++)
                    Put(w - 3, y, wall);
                Put(w - 2, screen + 1, Pick(style.Cabinets));
                Put(w - 2, screen + 2, style.Lamp, east);
            }
            Put(w - 2, 2, style.Machine);
            Put(w - 3, 2, Pick(style.Packing));
            Put(w - 1, 1, Pick(style.Freight));
            Put(1, h - 2, Pick(style.Freight));
            Put(2, h - 2, style.Pallet);
            Put(2, h - 2, Pick(style.Packing));
            if (civic)
            {
                for (var x = w - 4; x <= w - 2; x++)
                    Put(x, h - 1, settings.Sandbag, north);
                for (var y = h - 5; y <= h - 2; y++)
                    Put(w - 1, y, settings.Sandbag, east);
                Put(w - 4, h - 3, style.FoldingChair, west);
                Put(w - 5, h - 3, style.FoldingTable);
                Put(w - 5, h - 3, Pick(style.Drinks));
                if (w >= 14 && h >= 10)
                {
                    for (var y = screen + 2; y <= h - 2; y++)
                        Put(w - 7, y, wall);
                    Put(w - 6, screen + 2, wall);
                    Put(w - 8, h - 3, district.WarmLamp, west);
                    for (var x = w - 6; x <= w - 2; x++)
                    for (var y = h - 4; y < h; y++)
                        deck.Floors[Tile(x, y)] = style.Hardstand;
                }
                if (w >= 14)
                {
                    Put(4, h - 3, settings.Sandbag, south);
                    Put(5, h - 3, settings.Sandbag, south);
                    Put(5, h - 2, settings.Sandbag, west);
                    Put(6, h - 2, Pick(style.Crates));
                }
            }
            else if (flats || place == DistrictPlace.Classroom)
            {
                Put(w - 4, h - 2, district.ParlorTable);
                Put(w - 4, h - 2, Pick(style.Drinks));
                Put(w - 5, h - 2, style.FoldingChair, east);
                Put(w - 3, h - 2, style.FoldingChair, west);
                Put(w - 2, h - 1, Pick(style.Plants));
            }
            else
            {
                Put(w - 2, h - 2, Pick(style.Cabinets));
                Put(w - 3, h - 2, Pick(style.Benches));
                Put(w - 3, h - 2, Pick(style.Parts));
                Put(w - 4, h - 2, style.Stool);
            }
        }

        StreetStair(plan.Street, site, settings, wall);
        for (var level = 1; level <= roof; level++)
        {
            var first = level % 2 == 1;
            var direction = first ? rise : -rise;
            var xStair = first ? sx : 2 * pier - sx;
            var opening = Tile(xStair, sy);
            chart.Stairs.Add(new DistrictStair(site.Lot, opening, level - 1));
            Put(xStair, sy, settings.Stairs, direction > 0 ? south : north);
            deck = plan.Upper[level - 1];
            var archive = level == 1 && files;
            var floor = level == roof ? style.Hardstand : archive ? district.Concourse : flats ? district.Parquet : district.Boards;
            for (var x = 0; x <= w; x++)
            for (var y = 0; y <= h; y++)
            {
                var tile = Tile(x, y);
                if (tile == opening)
                    continue;
                var edge = x == 0 || x == w || y == 0 || y == h;
                deck.Floors.Add(tile, edge && level != roof ? district.Border : floor);
                if (!edge || level == roof)
                    continue;
                var window = (x == 0 || x == w) && (y == h - 5 || y == h - 4) ||
                    (y == 0 || y == h) && (x == w - 3 || x == w - 2);
                Put(x, y, window ? style.Window : wall);
            }
            if (level == roof)
                Roof(xStair, direction);
            else
            {
                Stairwell(direction);
                Lobby(archive);
                if (archive)
                    Archive(sy - direction);
                else
                    Suites(sy - direction);
            }
            Put(pier, sy, settings.StairSign, direction > 0 ? north : south);
        }
    }
}
