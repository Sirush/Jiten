using Jiten.Api.Services.UserVoices;
using Jiten.Core.Data.User;

namespace Jiten.Api.Dtos;

public sealed record UserVoiceDto(string Id, string Name, string Status, double DurationSeconds)
{
    public static UserVoiceDto From(UserVoice voice) =>
        new(UserVoiceIds.Format(voice.UserVoiceId), voice.Name, StatusOf(voice.Number), voice.DurationSeconds);

    public static string StatusOf(int? number) => number != null ? "active" : "draft";
}

public sealed record UserVoiceListDto(List<UserVoiceDto> Voices, int MaxVoices);

public sealed class UserVoiceRenameRequest
{
    public string? Name { get; set; }
}
