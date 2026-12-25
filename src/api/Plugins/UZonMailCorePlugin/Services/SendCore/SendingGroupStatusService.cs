using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Utils;
using UzonMail.DB.Extensions;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore
{
    public class SendingGroupStatusService(SqlContext db)
        : ISendingGroupStatusService,
            IScopedService<ISendingGroupStatusService>
    {
        public async Task UpdateSendingGroupStatus(
            long sendingGroupId,
            SendingGroupStatus status,
            string updateReason = ""
        )
        {
            await UpdateSendingGroupStatus([sendingGroupId], status, updateReason);
        }

        public async Task UpdateSendingGroupStatus(
            List<long> sendingGroupIds,
            SendingGroupStatus status,
            string updateReason = ""
        )
        {
            if (sendingGroupIds.Count == 0)
                return;

            await SendingGroupUpdater.UpdateStatusesAsync(
                db,
                sendingGroupIds,
                status,
                updateReason
            );
        }
    }
}
