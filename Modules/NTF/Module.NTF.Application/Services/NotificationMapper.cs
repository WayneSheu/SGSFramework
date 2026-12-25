using SGS.Modules.NTF.Application.Contracts;
using SGS.Modules.NTF.Application.Rules;
using SGS.Modules.NTF.Infrastructure.Entities;

namespace SGS.Modules.NTF.Application.Services;

internal static class NotificationMapper
{
    public static NotificationDto ToDto(this UserNotification n) => new(
        n.Id, n.Category, NotificationRules.SeverityName(n.Severity), n.Title, n.Message, n.Url, n.SourceModule, n.IsRead, n.CreatedAtUtc);
}
