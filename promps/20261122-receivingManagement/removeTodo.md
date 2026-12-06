# 移除 Todo 模块并优化收件管理

## 移除 Todo 模块

1. 移除 D:\Develop\Personal\UzonMail\src\web\src\pages\todoManager\ 模块，暂时不需要实现 Todo 功能, 并将消息中的 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\conversationTimeline\useMessageMenu.ts 转存为待办功能移除。
2. 移除后端相关的数据库设计

## 优化 ReceivingManager

优化 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\ReceivingManager.vue：

1. 修复 D:\Develop\Personal\UzonMail\src\web\src\components\mailMessage\MailBody.vue 消息体中的附件无法下载问题，如图所示，它只是一个 chip, 无法单击下载。![](image-5.png)
2. 优化 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\conversationTimeline\TimelineMessage.vue 消息体行为，在 message-heading 上单击时，应展开或折叠消息体，增强何用体验。
3. 优化 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\ReceivingConversationList.vue, 右键菜单应在整个消息项上能够弹出，但是实测时，在如图所示的消息项中，只能在 info 后面的 uyoufu 上弹出，但是第 3 个联系人又是正常的，进行修复 ![](image-6.png)，所有的联系人项都应该能弹出右键菜单。
4. 在 ReceivingConversationList.vue 会话项中，增加以下功能：

  - 修改名称：用于修改会话名称
  - 备注：用于添加会话备注，添加后，在会话项的名称后面，应显示一个适合的图标，鼠标悬停时，显示备注内容，单击图标能打开和编辑备注。
  - 设置优先级：设置会话的优先级别，优先级别越高，则排序越靠前。
  - 置顶
  - 取消置顶
  - 消息免打扰
  - 允许消息通知
  - 标记为未读
  - 收入分类：使用通用弹窗打开一个分类列表，允许用户选择或者输入新的分类名称，将聊天收入分类中后，还是在聊天会话中显示该分类，当单击该分类后，仅显示该分类下的聊天会话，和微信的“折叠的聊天”功能类似。

## 修复账号同步邮件时报错

当同步邮件时，会报错：`The IMAP server replied to the 'FETCH' command with a 'BAD' response: UID parameters. Check syntax and keep the command short enough (very long UID lists get truncated)`, 对其进行修复

## 增加通知提醒功能

1. 在桌面端 D:\Develop\Personal\UzonMail\src\win-desktop\UzonMailDesktop\WebMessage\HostObjects 中增加一个消息通知的接口，前端可以通过它发送消息通知。桌面端会进行图标闪烁和弹窗提醒。这个模块可以设计成通用的方式，今后可能会增加其它的通知方式，当单击消息时，可以跳转到对应的界面。
2. 可能需要修改 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\ReceivingManager.vue 路由，让其支持能够通过 query 参数定义到具体的会话和邮件，这样方便用户通过消息跳转到对应的界面；当用户刷新后，应在显示当前的会话所处的状态，而不是恢复为消息跳转时的状态。


## 其它说明

1. 本功能是完全重构版本，未进行发布，不需要考虑数据兼容问题，按整洁的方式进行重构。