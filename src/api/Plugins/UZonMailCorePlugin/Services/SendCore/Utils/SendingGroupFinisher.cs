using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.Notification.EmailNotifier;
using UzonMail.CorePlugin.SignalRHubs;
using UzonMail.CorePlugin.SignalRHubs.Extensions;
using UzonMail.CorePlugin.SignalRHubs.SendEmail;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Utils
{
    public class SendingGroupFinisher(
        SqlContext db,
        IHubContext<UzonMailHub, IUzonMailClient> hubContext,
        ISendingGroupFinishedNotifier notification
    ) : IScopedService
    {
        public async Task SetSendingGroupStatusAndNotify(
            long sendingGroupId,
            SendingGroupStatus status,
            DateTime groupTaskStartDate
        )
        {
            var sendingGroup = await SendingGroupUpdater.UpdateAndNotifyAsync(
                db,
                sendingGroupId,
                hubContext,
                groupTaskStartDate,
                status
            );

            await notification.Notify(sendingGroup);
        }
    }
}
