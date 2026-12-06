using SGSFramework.Core.FileManagement;

namespace SGS.Modules.MTG.Application.Services;

/// <summary>會議助理模組（僅經 MTG 授權後存取） 宣告自己的檔案分類（FMS 併入組態；可由 Host appsettings 的 FileManagement:Categories 同代碼覆寫）</summary>
public sealed class MTGFileCategories : IFileCategoryContributor
{
    public string ModuleName => "MTG";

    public IReadOnlyCollection<FileCategoryDefinition> GetCategories() =>
    [
        // 會議錄音：僅開放音訊容器格式（FMS 驗證檔頭簽章）；單檔 100MB，須 ≥ Meeting:Whisper:MaxAudioBytes
        new(MeetingAudioService.FileCategory, "meeting-audio",
            [".wav", ".mp3", ".m4a", ".mp4", ".ogg", ".oga", ".flac", ".webm"], 104857600),
    ];
}
