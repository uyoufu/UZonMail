namespace UzonMail.CorePlugin.Services.SendCore.Interfaces
{
    public interface ISendingWorkerCoordinator
    {
        int RunningTasksCount { get; }

        void RegisterTenant(long userId, long organizationId);

        Task StartSendingAsync(CancellationToken cancellationToken = default);
    }
}
