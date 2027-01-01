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
    private (IVoteHandle Daylight, IVoteHandle Season, IVoteHandle Infantry)? _crocusVotes;
    private TimeSpan _crocusVoteEnd;
    private bool? _startAfterCrocusVotes;
    private bool _crocusSelected;
    private DaylightChoice _daylightChoice = DaylightChoice.Random;
    private SeasonChoice _seasonChoice = SeasonChoice.Random;
    internal bool CrocusInfantryEnabled { get; private set; } = true;

    private enum DaylightChoice : byte
    {
        Day,
        Night,
        Random,
    }

    private enum SeasonChoice : byte
    {
        Summer,
        Winter,
        Random,
    }

    private void OnLobbyPresetSelected(bool force)
    {
        if (!_postInitialized || _startingRound || !LobbyEnabled || RunLevel != GameRunLevel.PreRoundLobby)
            return;

        var crocus = Preset?.ID == CrocusPreset;
        if (force && CurrentPreset is { } current && crocus != (current.ID == CrocusPreset))
        {
            RestartRound();
            _votes.ActivePresetVote?.Cancel();
            return;
        }

        if (crocus)
        {
            _crocusSelected = true;
            _votes.ActivePresetVote?.Cancel();
        }
        else if (CurrentPreset == null)
            ResetCrocusVotes();
    }

    private bool UpdateCrocusLobby()
    {
        if (_startingRound || CurrentPreset != null)
            return false;

        if (Preset?.ID != CrocusPreset)
            return LobbyEnabled && !CanUpdateMap() && _votes.ActivePresetVote?.VotesPerOption.ContainsKey(CrocusPreset) == true;

        if (WaitForCrocusVotes())
            return true;

        if (_startAfterCrocusVotes is not { } force)
            return false;

        _startAfterCrocusVotes = null;
        StartRound(force);
        return true;
    }

    private bool WaitForCrocusVotes(bool? start = null)
    {
        if (CurrentPreset != null || Preset?.ID != CrocusPreset || RunLevel != GameRunLevel.PreRoundLobby)
            return false;

        if (start is { } force && _startAfterCrocusVotes is { } queued)
        {
            _startAfterCrocusVotes = force || queued;
            return true;
        }

        if (!LobbyEnabled || _playerGameStatuses.Count == 0 || _playerManager.PlayerCount == 0)
        {
            CancelPendingCrocusVotes();
            return false;
        }

        if (_votes.ActivePresetVote is { } presetVote)
        {
            if (!_crocusSelected && start == null && _startAfterCrocusVotes == null)
                return true;

            presetVote.Cancel();
        }

        _crocusSelected = false;
        if (_crocusVotes is { } votes)
        {
            if (votes.Daylight.Finished && votes.Season.Finished && votes.Infantry.Finished)
                return false;
            if (start == null)
                return true;
        }
        else
        {
            if (!_prototypeManager.TryIndex(ClimateRule, out var prototype) ||
                !prototype.TryComp<CrocusClimateComponent>(out var config, Factory))
                return false;

            CreateCrocusVotes(config.VoteDuration);
        }

        _startAfterCrocusVotes = start;
        var end = (Paused ? _pauseTime : _gameTiming.CurTime) + (_crocusVoteEnd - _gameTiming.RealTime);
        if (start != null || _roundStartTime < end)
        {
            _roundStartTime = end;
            RaiseNetworkEvent(new TickerLobbyCountdownEvent(_roundStartTime, Paused));
        }

        return true;
    }

    private void CreateCrocusVotes(TimeSpan duration)
    {
        var server = Loc.GetString("ui-vote-initiator-server");
        var random = Loc.GetString("crocus-climate-random");
        var daylight = _votes.CreateVote(new VoteOptions
        {
            Title = Loc.GetString("crocus-climate-vote-title"),
            InitiatorText = server,
            Duration = duration,
            Options =
            {
                (Loc.GetString("crocus-climate-day"), DaylightChoice.Day),
                (Loc.GetString("crocus-climate-night"), DaylightChoice.Night),
                (random, DaylightChoice.Random),
            },
        });
        var season = _votes.CreateVote(new VoteOptions
        {
            Title = Loc.GetString("crocus-climate-season-vote-title"),
            InitiatorText = server,
            Duration = duration,
            Options =
            {
                (Loc.GetString("crocus-climate-summer"), SeasonChoice.Summer),
                (Loc.GetString("crocus-climate-winter"), SeasonChoice.Winter),
                (random, SeasonChoice.Random),
            },
        });

        var infantry = _votes.CreateVote(new VoteOptions
        {
            Title = Loc.GetString("crocus-infantry-vote-title"),
            InitiatorText = server,
            Duration = duration,
            Options =
            {
                (Loc.GetString("crocus-infantry-vote-yes"), true),
                (Loc.GetString("crocus-infantry-vote-no"), false),
            },
        });

        _crocusVotes = (daylight, season, infantry);
        _crocusVoteEnd = _gameTiming.RealTime + duration;
        daylight.OnFinished += OnCrocusVoteFinished;
        season.OnFinished += OnCrocusVoteFinished;
        infantry.OnFinished += OnCrocusVoteFinished;
    }

    private void OnCrocusVoteFinished(IVoteHandle vote, VoteFinishedEventArgs args)
    {
        if (_crocusVotes is not { } votes || vote.Cancelled || vote.CastVotes.Count == 0)
            return;

        if (vote == votes.Daylight)
            _daylightChoice = (DaylightChoice) _robustRandom.Pick(args.Winners);
        else if (vote == votes.Season)
            _seasonChoice = (SeasonChoice) _robustRandom.Pick(args.Winners);
        else if (vote == votes.Infantry && args.Winner is bool enabled)
            CrocusInfantryEnabled = enabled;
    }

    internal bool? CrocusWinter => _seasonChoice switch
    {
        SeasonChoice.Summer => false,
        SeasonChoice.Winter => true,
        _ => null,
    };

    internal bool ResolveCrocusDay()
    {
        var choice = _daylightChoice;
        ResetCrocusVotes();
        return choice switch
        {
            DaylightChoice.Day => true,
            DaylightChoice.Night => false,
            _ => _robustRandom.Prob(0.5f),
        };
    }

    private void CancelPendingCrocusVotes()
    {
        if (_crocusVotes is not { } votes)
            return;

        if (!votes.Daylight.Finished)
            votes.Daylight.Cancel();
        if (!votes.Season.Finished)
            votes.Season.Cancel();
        if (!votes.Infantry.Finished)
            votes.Infantry.Cancel();
    }

    private void ResetCrocusVotes()
    {
        CancelPendingCrocusVotes();
        _crocusVotes = null;
        _daylightChoice = DaylightChoice.Random;
        _seasonChoice = SeasonChoice.Random;
        CrocusInfantryEnabled = true;
        _startAfterCrocusVotes = null;
        _crocusSelected = false;
    }
}
