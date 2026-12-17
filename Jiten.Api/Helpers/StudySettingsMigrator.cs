using Jiten.Api.Dtos;

namespace Jiten.Api.Helpers;

/// <summary>Brings a stored settings blob up to the current defaults for settings whose default has changed.</summary>
public static class StudySettingsMigrator
{
    public const int CurrentAudioDefaultsVersion = 1;
    public const int CurrentCardLayoutVersion = 1;
    public const int MaxCardLayoutBlocksPerSide = 30;

    private const string CardNoteBlock = "cardNote";
    private const string HeadwordBlock = "headword";

    /// <summary>
    /// Idempotent, and applied to incoming requests as well as stored blobs: a client running cached JS PUTs
    /// version 0 with its pre-migration values, which must not undo the rollout.
    /// </summary>
    public static StudySettingsDto Apply(StudySettingsDto settings)
    {
        if (settings.AudioDefaultsVersion < CurrentAudioDefaultsVersion)
        {
            settings.AutoPlayCustomAudio = true;
            settings.AutoPlayCustomAudioPosition = CardAudioAutoPlayPosition.Back;
            settings.CustomAudioReplacesHeadword = true;
            settings.CustomAudioReplacesSentence = true;
            settings.AudioDefaultsVersion = CurrentAudioDefaultsVersion;
        }

        if (settings.CardLayoutVersion < CurrentCardLayoutVersion)
        {
            AddCardNoteBlock(settings.CardLayout);
            foreach (var preset in settings.CardLayoutPresets ?? [])
                AddCardNoteBlock(preset.Layout);
            settings.CardLayoutVersion = CurrentCardLayoutVersion;
        }

        return settings;
    }

    /// <summary>Skips an empty layout, which is how a client clears one, and a full front, whose last block would be cut.</summary>
    private static void AddCardNoteBlock(CardLayoutDto? layout)
    {
        if (layout?.Front is not { } front || layout.Back is not { } back) return;
        if (front.Count + back.Count == 0 || front.Count >= MaxCardLayoutBlocksPerSide) return;
        if (front.Concat(back).Any(b => b.Type == CardNoteBlock)) return;

        var headword = front.FindLastIndex(b => b.Type == HeadwordBlock);
        front.Insert(headword >= 0 ? headword + 1 : front.Count, new CardLayoutBlockDto { Id = "card-note", Type = CardNoteBlock });
    }
}
