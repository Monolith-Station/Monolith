using Content.Server._Mono.Crocus;
using Content.Server.Voting;
using Content.Server.Voting.Managers;
using Content.Shared.GameTicking;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.GameTicking;

public sealed partial class GameTicker
{
    [Dependency] private IVoteManager _votes = default!;

    private const string CrocusPreset = "MonoCrocus";
    private static EntProtoId ClimateRule = "CrocusClimate";
    private IVoteHandle? _daylightVote;
    private TimeSpan _daylightVoteEnd;
    private bool? _startAfterDaylightVote;
    private bool _crocusSelected;
    private DaylightChoice _daylightChoice = DaylightChoice.Random;

    private enum DaylightChoice : byte
    {
        Day,
        Night,
        Random,
    }

    private void OnLobbyPresetSelected(bool force)
    {
        if (!_postInitialized || _startingRound || !LobbyEnabled || RunLevel != GameRunLevel.PreRoundLobby)
            return;

        if (Preset?.ID != CrocusPreset)
        {
            ResetDaylightVote();
            return;
        }

        if (force && CurrentPreset is { ID: not CrocusPreset })
            RestartRound();

        _crocusSelected = true;
        _votes.ActivePresetVote?.Cancel();
    }

    private bool UpdateCrocusLobby()
    {
        if (_startingRound || !LobbyEnabled)
            return false;

        if ((CurrentPreset ?? Preset)?.ID != CrocusPreset)
            return !CanUpdateMap() && _votes.ActivePresetVote?.VotesPerOption.ContainsKey(CrocusPreset) == true;

        if (WaitForDaylightVote())
            return true;

        if (_startAfterDaylightVote is not { } force)
            return false;

        _startAfterDaylightVote = null;
        StartRound(force);
        return true;
    }

    private bool WaitForDaylightVote(bool? start = null)
    {
        if ((CurrentPreset ?? Preset)?.ID != CrocusPreset || RunLevel != GameRunLevel.PreRoundLobby ||
            !LobbyEnabled || _playerGameStatuses.Count == 0 || _playerManager.PlayerCount == 0)
            return false;

        if (_votes.ActivePresetVote is { } presetVote)
        {
            if (!_crocusSelected && start == null && _startAfterDaylightVote == null)
                return true;

            presetVote.Cancel();
        }

        _crocusSelected = false;

        if (_daylightVote == null)
        {
            if (!_prototypeManager.Index(ClimateRule).TryComp<CrocusClimateComponent>(out var config, Factory))
                return false;

            _daylightVote = _votes.CreateVote(new VoteOptions
            {
                Title = Loc.GetString("crocus-climate-vote-title"),
                InitiatorText = Loc.GetString("ui-vote-initiator-server"),
                Duration = config.VoteDuration,
                Options =
                {
                    (Loc.GetString("crocus-climate-day"), DaylightChoice.Day),
                    (Loc.GetString("crocus-climate-night"), DaylightChoice.Night),
                    (Loc.GetString("crocus-climate-random"), DaylightChoice.Random),
                },
            });
            _daylightVote.OnFinished += OnDaylightVoteFinished;
            _daylightVoteEnd = _gameTiming.RealTime + config.VoteDuration;
        }
        else if (_daylightVote.Finished || start == null)
            return !_daylightVote.Finished;

        if (start is { } force)
        {
            var queued = _startAfterDaylightVote;
            _startAfterDaylightVote = force || queued == true;
            if (queued != null)
                return true;
        }

        var end = (Paused ? _pauseTime : _gameTiming.CurTime) + (_daylightVoteEnd - _gameTiming.RealTime);
        if (start != null || _roundStartTime < end)
        {
            _roundStartTime = end;
            RaiseNetworkEvent(new TickerLobbyCountdownEvent(_roundStartTime, Paused));
        }

        return true;
    }

    private void OnDaylightVoteFinished(IVoteHandle vote, VoteFinishedEventArgs args)
    {
        if (vote.CastVotes.Count > 0)
            _daylightChoice = (DaylightChoice) _robustRandom.Pick(args.Winners);
    }

    internal bool ResolveCrocusDay()
    {
        var choice = _daylightChoice;
        ResetDaylightVote();
        return choice switch
        {
            DaylightChoice.Day => true,
            DaylightChoice.Night => false,
            _ => _robustRandom.Prob(0.5f),
        };
    }

    private void ResetDaylightVote()
    {
        if (_daylightVote is { Finished: false })
            _daylightVote.Cancel();
        _daylightVote = null;
        _daylightChoice = DaylightChoice.Random;
        _startAfterDaylightVote = null;
        _crocusSelected = false;
    }
}
