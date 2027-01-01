using Content.Server._EinsteinEngines.Language;
using Content.Shared.Chat;
using Robust.Shared.Player;

namespace Content.Server.Chat.Systems;

public sealed partial class ChatSystem
{
    public bool BlockedSpeech(EntityUid source, ICommonSession player, string input)
    {
        var prepared = PrepareSpeech(source, input, out var prefix, out _);
        return BlockedSpeech(source, player, input, prefix + prepared, false, InGameICChatType.Speak);
    }

    private bool BlockedSpeech(EntityUid source, ICommonSession player, string input, string prepared,
        bool checkRadio, InGameICChatType type)
    {
        var text = SpeechBody(source, prepared, checkRadio, type);
        var original = input == prepared ? null : SpeechBody(source, input, checkRadio, type);
        return _autoMod.Blocked(player, text, original == text ? null : original);
    }

    private string SpeechBody(EntityUid source, string text, bool checkRadio, InGameICChatType type)
    {
        if (text.StartsWith(LanguageSystem.ChatPrefixChar))
            _language.GetLanguageFromPrefix(source, ref text, out _, true);
        if (checkRadio && text.Length > 0 && text[0] is RadioCommonPrefix or RadioChannelPrefix or RadioChannelAltPrefix)
        {
            TryProccessRadioMessage(source, text, out text, out _, quiet: true);
            if (text.StartsWith(LanguageSystem.ChatPrefixChar))
                _language.GetLanguageFromPrefix(source, ref text, out _, true);
        }
        else if (type == InGameICChatType.CollectiveMind && text.StartsWith(CollectiveMindPrefix))
            TryProccessCollectiveMindMessage(source, text, out text, out _, quiet: true);

        return text;
    }
}
