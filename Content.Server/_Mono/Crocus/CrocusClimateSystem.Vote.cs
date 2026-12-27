using System.Linq;
using Content.Server.GameTicking;
using Content.Server.Voting;
using Content.Server.Voting.Managers;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusClimateSystem
{
    [Dependency] private IVoteManager _votes = default!;

    private static EntProtoId ClimateRule = "CrocusClimate";
    private IVoteHandle? _vote;
    private IVoteHandle? _waitingFor;
    private bool _starting;

    private enum Choice : byte
    {
        Day,
        Night,
        Random,
    }

    public override void Update(float frameTime)
    {
        if (GameTicker.RunLevel == GameRunLevel.InRound)
        {
            if (GameTicker.CurrentPreset?.ID == "MonoCrocus")
                base.Update(frameTime);
            return;
        }

        if (_starting || GameTicker.RunLevel != GameRunLevel.PreRoundLobby || !GameTicker.LobbyEnabled)
            return;

        if ((GameTicker.CurrentPreset ?? GameTicker.Preset)?.ID != "MonoCrocus")
        {
            if (_vote != null)
                ResetVote();
            return;
        }

        if (_vote != null || _waitingFor is { Finished: false } || GameTicker.PlayerGameStatuses.Count == 0)
            return;

        _waitingFor = _votes.ActiveVotes.FirstOrDefault(vote => !vote.Finished);
        if (_waitingFor != null || !_prototypes.Index(ClimateRule).TryComp<CrocusClimateComponent>(out var config, Factory))
            return;

        _vote = _votes.CreateVote(new VoteOptions
        {
            Title = Loc.GetString("crocus-climate-vote-title"),
            InitiatorText = Loc.GetString("ui-vote-initiator-server"),
            Duration = config.VoteDuration,
            Options =
            {
                (Loc.GetString("crocus-climate-day"), Choice.Day),
                (Loc.GetString("crocus-climate-night"), Choice.Night),
                (Loc.GetString("crocus-climate-random"), Choice.Random),
            },
        });
    }

    private bool ResolveDay()
    {
        if (_vote is not { Cancelled: false } vote || vote.CastVotes.Count == 0)
            return RobustRandom.Prob(0.5f);

        var counts = vote.VotesPerOption;
        var highest = counts.Values.Max();
        var tied = counts.Where(pair => pair.Value == highest).Select(pair => (Choice) pair.Key).ToArray();
        return RobustRandom.Pick(tied) switch
        {
            Choice.Day => true,
            Choice.Night => false,
            _ => RobustRandom.Prob(0.5f),
        };
    }

    private void ResetVote()
    {
        if (_vote is { Finished: false })
            _vote.Cancel();
        _vote = null;
        _waitingFor = null;
        _starting = false;
    }
}
