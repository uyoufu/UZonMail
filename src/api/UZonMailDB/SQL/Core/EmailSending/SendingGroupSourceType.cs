namespace UzonMail.DB.SQL.Core.EmailSending
{
    public enum SendingGroupSourceType
    {
        Manual = 0, // 手动创建

        API = 1, // API 创建

        ConversationReply = 2,

        ConversationNew = 4,
    }
}
