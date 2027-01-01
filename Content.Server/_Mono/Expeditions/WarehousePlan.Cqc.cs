using Content.Shared._Mono.Expeditions;
using Content.Shared.Procedural;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    public void BuildCqc(CqcDunGen config)
    {
        var bay = config.Bay;
        var hall = bay - 3;
        var edge = hall + 2 * bay;
        var depth = hall + bay;
        int[] xs = [-edge, -hall - bay, -hall, hall, hall + bay, edge];
        int[] ys = [-depth, -hall, hall, depth];
        var rooms = new DungeonRoom[5, 3];
        Roofs.Add(new Box2i(At(-edge, -depth), At(edge + 1, depth + 1)));

        for (var col = 0; col < 5; col++)
        for (var row = 0; row < 3; row++)
        {
            var left = xs[col];
            var right = xs[col + 1];
            var bottom = ys[row];
            var top = ys[row + 1];
            var office = row != 1 && random.Next(2) == 0;
            var room = Shell(left, right, bottom, top, office ? Pick(style.Office) :
                row == 1 ? Pick(style.Storage) : Pick(style.Workshop));
            rooms[col, row] = room;
            Add(left + 1, bottom + 1, style.Lamp, true);
            Add(right - 1, top - 1, style.Lamp);
            var x = (left + right) / 2;
            var y = (bottom + top) / 2;
            var side = random.Next(2) == 0 ? 1 : -1;
            if (row == 1 && col is 0 or 4)
            {
                var front = col == 0 ? right - 2 : left + 2;
                for (var i = -1; i <= 1; i++)
                    Place(room, front, i + side, style.Wall);
                Place(room, x, -side * 3, Pick(style.Crates));
                Place(room, x + 1, -side * 3, Pick(style.Freight));
            }
            else if (col == 2 && row == 1)
            {
                foreach (var sign in new[] { -1, 1 })
                {
                    var end = sign * 3;
                    for (var i = -1; i <= 2; i++)
                        Place(room, end, sign * side * i, style.Wall);
                    Place(room, end - sign, sign * side * 2, style.Wall);
                    Place(room, sign, -sign * side * 3, Pick(style.Crates));
                    Place(room, sign * 2, -sign * side * 3, Pick(style.Freight));
                }
            }
            else if (office)
            {
                var desk = Pick(style.Desks);
                for (var i = -1; i <= 1; i++)
                    Place(room, x + i, y - side, desk);
                Seat(room, x, y - 2 * side, Pick(style.Chairs), side < 0);
                Add(x + 1, y - side, Pick(style.Stationery));
                Place(room, x - 2, y + side, Pick(style.Filing));
                Place(room, x - 2, y + 2 * side, Pick(style.Filing));
                Place(room, x + 2, y + 2 * side, Pick(style.Plants));
            }
            else
            {
                var horizontal = random.Next(2) == 0;
                var stack = Pick(style.Crates);
                for (var i = -2; i <= 1; i++)
                {
                    Place(room, x + (horizontal ? i : side), y + (horizontal ? side : i), style.Wall);
                    if (i < 1)
                        Place(room, x + (horizontal ? i + 1 : -2 * side), y + (horizontal ? -2 * side : i + 1), stack);
                }
                Place(room, x + (horizontal ? 1 : 0), y + (horizontal ? 0 : 1), style.Wall);
            }
            Finish(room);
        }

        for (var col = 0; col < 5; col++)
        for (var row = 0; row < 3; row++)
        {
            var room = rooms[col, row];
            if (col < 4)
                Connect(room, rooms[col + 1, row], xs[col + 1], ys[row], ys[row + 1], true);
            if (row < 2)
                Connect(room, rooms[col, row + 1], ys[row + 1], xs[col], xs[col + 1], false);
        }

        foreach (var sign in new[] { -1, 1 })
        {
            var room = rooms[sign < 0 ? 0 : 4, 1];
            Opening(room, edge * sign, 0, -sign, 0);
            Add(edge * sign, 0, style.WorkshopDoor);
        }
        Dungeon.Rebuild();

        void Connect(DungeonRoom a, DungeonRoom b, int seam, int low, int high, bool vertical)
        {
            var offset = random.Next(low + 2, high - 2);
            var door = random.NextDouble() < config.DoorChance;
            for (var i = 0; i < (door ? 1 : 2); i++)
            {
                var x = vertical ? seam : offset + i;
                var y = vertical ? offset + i : seam;
                Opening(a, x, y, vertical ? -1 : 0, vertical ? 0 : -1);
                Opening(b, x, y, vertical ? 1 : 0, vertical ? 0 : 1);
                if (door)
                    Add(x, y, random.Next(2) == 0 ? style.OfficeDoor : style.WorkshopDoor);
            }

            if (random.NextDouble() < config.WindowChance)
            {
                var pane = offset < (low + high) / 2 ? high - 2 : low + 2;
                Window(vertical ? seam : pane, vertical ? pane : seam);
            }
        }
    }
}
