using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicDepotSystem
{
    private int _challengeId;
    private List<List<int>>? _circuits;

    private StrategicChallenge GenerateChallenge(StrategicInterlock kind, StrategicSecurityPrototype config)
    {
        var challenge = new StrategicChallenge { Kind = kind, Id = ++_challengeId };
        switch (kind)
        {
            case StrategicInterlock.Route:
                GenerateRoute(challenge, config);
                break;
            case StrategicInterlock.Matrix:
                GenerateMatrix(challenge, config);
                break;
            case StrategicInterlock.Circuit:
                _circuits ??= GroupCircuitsByMinimumMoves();
                challenge.Limit = Math.Clamp(config.MaxSwitches, 1, _circuits.Count - 1);
                var minimum = Math.Clamp(config.MinSwitches, 1, challenge.Limit);
                challenge.Lights = _random.Pick(_circuits[_random.Next(minimum, challenge.Limit + 1)]);
                break;
        }
        return challenge;
    }

    private static List<List<int>> GroupCircuitsByMinimumMoves()
    {
        var seen = new HashSet<int> { 0 };
        var groups = new List<List<int>> { new() { 0 } };
        while (true)
        {
            var next = new List<int>();
            foreach (var lights in groups[^1])
            {
                for (var i = 0; i < StrategicCircuit.Size; i++)
                {
                    var board = lights ^ StrategicCircuit.Toggle(1 << i);
                    if (seen.Add(board))
                        next.Add(board);
                }
            }

            if (next.Count == 0)
                return groups;
            groups.Add(next);
        }
    }

    private void GenerateRoute(StrategicChallenge challenge, StrategicSecurityPrototype config)
    {
        const int width = StrategicChallenge.Width;
        var length = Math.Clamp(config.RouteLength, width - 1, StrategicChallenge.Size - 1);
        var row = _random.Next(width);
        var exitParity = (row + length - (width - 1)) % 2;
        var exit = _random.Next(width / 2) * 2 + exitParity;
        var turn = _random.Next(1, width - 1);
        var path = new List<int>(StrategicChallenge.Size);
        for (var column = 0; column < width; column++)
        {
            path.Add(row * width + column);
            if (column != turn)
                continue;
            while (row != exit)
            {
                row += Math.Sign(exit - row);
                path.Add(row * width + column);
            }
        }

        var detours = new List<(int Index, int Offset)>();
        while (path.Count <= length)
        {
            detours.Clear();
            for (var i = 1; i < path.Count; i++)
            {
                var a = path[i - 1];
                var b = path[i];
                var step = Math.Abs(b - a) == 1 ? width : 1;
                for (var offset = -step; offset <= step; offset += 2 * step)
                {
                    if (a + offset < 0 || a + offset >= StrategicChallenge.Size ||
                        (step == 1 && a / width != (a + offset) / width) ||
                        path.Contains(a + offset) || path.Contains(b + offset))
                        continue;
                    detours.Add((i, offset));
                }
            }
            if (detours.Count == 0)
                break;

            var (index, shift) = _random.Pick(detours);
            path.Insert(index, path[index - 1] + shift);
            path.Insert(index + 1, path[index + 1] + shift);
        }

        challenge.Source = path[0];
        challenge.Sink = path[^1];
        challenge.Limit = path.Count - 1;
        for (var i = 1; i < path.Count - 1; i++)
        {
            if (path[i] - path[i - 1] == path[i + 1] - path[i])
                challenge.Straights++;
            else
                challenge.Bends++;
        }

        var available = new List<int>(StrategicChallenge.Size);
        for (var cell = 0; cell < StrategicChallenge.Size; cell++)
        {
            if (!path.Contains(cell))
                available.Add(cell);
        }
        for (var i = 0; i < config.BlockedCells && available.Count > 0; i++)
            challenge.Blocked |= 1UL << _random.PickAndTake(available);
    }

    private void GenerateMatrix(StrategicChallenge challenge, StrategicSecurityPrototype config)
    {
        const int width = StrategicChallenge.Width;
        const int maxBuffer = width * 2 - 1;
        var count = Math.Clamp(config.TargetCount, 2, maxBuffer / 2);
        var length = Math.Clamp(config.SequenceLength, 2, maxBuffer / count);
        challenge.Limit = Math.Clamp(config.BufferSize, count * length, maxBuffer);
        challenge.SequenceLength = length;
        challenge.Targets = new byte[count * length];
        challenge.Cells = new byte[StrategicChallenge.Size];

        Span<byte> symbols = [0x0F, 0x31, 0x4A, 0x62, 0xA8, 0xC5];
        Span<int> rows = stackalloc int[width];
        Span<int> columns = stackalloc int[width];
        Span<int> order = stackalloc int[count];
        for (var i = 0; i < width; i++)
            rows[i] = columns[i] = i;
        for (var i = 0; i < count; i++)
            order[i] = i;
        _random.Shuffle(symbols);
        _random.Shuffle(rows[1..]);
        _random.Shuffle(columns);
        _random.Shuffle(order);

        var gap = _random.Next(challenge.Limit - count * length + 1);
        for (var i = 0; i < count; i++)
        {
            var target = order[i] * length;
            for (var j = 0; j < length; j++)
            {
                var step = i * length + j + (i == 0 ? 0 : gap);
                var cell = rows[(step + 1) / 2] * width + columns[step / 2];
                var code = j == 0 ? symbols[i] : symbols[_random.Next(symbols.Length)];
                challenge.Cells[cell] = challenge.Targets[target + j] = code;
            }

            if (i == 0)
                continue;

            var decoy = columns[width - i];
            challenge.Cells[decoy] = challenge.Targets[target];
            challenge.Cells[rows[1] * width + decoy] = challenge.Targets[target + 1];
        }

        for (var i = 0; i < challenge.Cells.Length; i++)
        {
            if (challenge.Cells[i] == 0)
                challenge.Cells[i] = symbols[_random.Next(symbols.Length)];
        }
    }
}
