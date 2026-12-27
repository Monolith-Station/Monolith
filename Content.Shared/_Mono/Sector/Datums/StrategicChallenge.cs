using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Datums;

[Serializable, NetSerializable]
public enum StrategicInterlock : byte
{
    Route,
    Matrix,
    Circuit,
}

[Serializable, NetSerializable]
public sealed class StrategicChallenge
{
    public const int Width = 6;
    public const int Size = Width * Width;

    public int Id;
    public StrategicInterlock Kind;
    public int Limit;
    public int Lights;
    public ulong Blocked;
    public int Source;
    public int Sink;
    public int Straights;
    public int Bends;
    public byte[] Cells = [];
    public byte[] Targets = [];
    public int SequenceLength;
    public int TargetCount => SequenceLength == 0 ? 0 : Targets.Length / SequenceLength;

    public bool CanPlay(in StrategicBoard state, int cell)
    {
        if (state.Solved || state.Count >= Limit)
            return false;

        if (Kind == StrategicInterlock.Circuit)
            return cell is >= 0 and < StrategicCircuit.Size;

        if (cell is < 0 or >= Size || (state.Used & (1UL << cell)) != 0)
            return false;

        if (Kind == StrategicInterlock.Matrix)
        {
            return state.Count % 2 == 0
                ? cell / Width == state.Last / Width
                : cell % Width == state.Last % Width;
        }

        if ((cell == Sink) != (state.Count + 1 == Limit))
            return false;

        var distance = Math.Abs(cell / Width - state.Last / Width) + Math.Abs(cell % Width - state.Last % Width);
        return distance == 1 && (state.Count == 0 ||
            (cell - state.Last == state.Direction ? state.Straights > 0 : state.Bends > 0));
    }

    public bool TryPlay(ReadOnlySpan<byte> moves, out StrategicBoard state)
    {
        state = new StrategicBoard
        {
            Last = Source,
            Used = Kind == StrategicInterlock.Route ? Blocked | (1UL << Source) : 0,
            Straights = Straights,
            Bends = Bends,
            Lights = Lights,
        };
        if (moves.Length > Limit)
            return false;

        foreach (var cell in moves)
        {
            if (!CanPlay(state, cell))
                return false;

            switch (Kind)
            {
                case StrategicInterlock.Route:
                    var direction = cell - state.Last;
                    if (state.Count > 0)
                    {
                        if (state.Direction == direction)
                            state.Straights--;
                        else
                            state.Bends--;
                    }
                    state.Direction = direction;
                    state.Solved = cell == Sink && state.Straights == 0 && state.Bends == 0;
                    break;
                case StrategicInterlock.Matrix:
                    if (state.Count + 1 >= SequenceLength)
                    {
                        var tail = moves.Slice(state.Count + 1 - SequenceLength, SequenceLength);
                        for (var i = 0; i < TargetCount; i++)
                        {
                            if (Matches(tail, i * SequenceLength))
                                state.Matched |= 1 << i;
                        }
                        state.Solved = state.Matched == (1 << TargetCount) - 1;
                    }
                    break;
                case StrategicInterlock.Circuit:
                    state.Lights ^= StrategicCircuit.Toggle(1 << cell);
                    state.Solved = state.Lights == 0;
                    break;
                default:
                    return false;
            }
            state.Used |= 1UL << cell;
            state.Last = cell;
            state.Count++;
        }
        return true;
    }

    private bool Matches(ReadOnlySpan<byte> moves, int offset)
    {
        for (var i = 0; i < moves.Length; i++)
        {
            if (Cells[moves[i]] != Targets[offset + i])
                return false;
        }
        return true;
    }
}

public struct StrategicBoard
{
    public int Count;
    public ulong Used;
    public int Last;
    public int Direction;
    public int Straights;
    public int Bends;
    public int Lights;
    public int Matched;
    public bool Solved;
}
