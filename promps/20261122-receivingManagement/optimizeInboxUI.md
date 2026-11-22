# 优化 Receiving Management 中 Inbox 页面的 UI

按以下需要进行优化：

## 增强 ReceivingConversationList 搜索功能

1. 该搜索目前只能搜索会话与联系人，需要增强对邮箱账户和收件邮箱的搜索，这样可以像聊天一样，搜索出来后，为其发送邮件，当前只能对已经有往来的邮箱回复，无法新建发件
2. 搜索时，允许对添加的标签进行搜索，这样可以快速找到包含该标签的会话与联系人

**源码位置**

D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\ReceivingConversationList.vue

## 优化联系人功能触发逻辑

- 将添加标签的功能触发改为在联系人上右键，通过右键菜单管理功能，不再在右侧通过图标打开，移除右侧 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\ConversationTimeline.vue 上的标签按钮。

## 优化标签弹窗

优化 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\TagManagerDialog.vue，现在的标签不适用于标签非常多的情况。

新版本的布局如下：

总体采用左右布局，右侧用于对标签进行设置；左侧用于过滤、选择、取消标签。

左侧部分从上到下：

- q-select 框，允许搜索、多选、允许新增值
- 下方显示用户选中的标签，使用 q-chip 组件，允许用户移除、单击选择。
- 当选中标签后，显示右侧区域，可以对其进行详细的设置：修改 label 名称、设置图标、设置颜色、显示模式(仅图标、仅名称、图标+名称)
- 在会话列表中，标签也要根据上述设置，显示不同的图标、颜色

右侧部分为设置单个标签的属性：

- 图标：设置标签的图标，用户可以从图标库中选择一个图标。
- 名称：设置标签的名称，用户可以自定义标签的名称。
- 颜色：选择标签的颜色，颜色组件不要使用 input 的 type="color"，而是使用 q-button 结合 q-color-picker 组件在 D:\Develop\Personal\UzonMail\src\web\src\components\ 中定义一个全局的颜色选择器，button 的颜色即为选中的颜色。

## 优化会话列表与会话timeline之间的动态变宽逻辑

当向左减少会话宽度时，头部的搜索和会话摘要的最小宽度大于 splitter 的宽度，导致部分显示不全，保持同步宽度，避免遮挡问题 ![遮挡截图](image.png)

## 重构 ConversationTimeline 模块

将其中的实现按功能或者领域拆分为不同的组件，减少 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\ConversationTimeline.vue 的复杂度，整个实现拆分到子目录中。

**拆分消息为单独组件**

- 将单条邮件消息功能拆分为独立的组件
- 消息功能中，增加删除功能，用于删除该封邮件
- 消息组件要自适应，在小屏的设备上，显示不全，如图所示 ![](image-1.png)

**头部信息拆分为独立组件**

- 头部的联系人展示区拆分为独立的组件

**在简要消息的正文区，增加右键功能**

- 在简要消息的正文中，支持通过右键调用消息的所有功能；这样顶部的功能区就可以只放重要的功能即可，如图 ![](image-2.png)

**其它优化**

1. 未展开的邮件需要使用图标进行标记，方便用户区分哪些已经打开过

## 优化回复模块

源码位置：D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\ReplyComposer.vue

1. 回复模块应根据宽度自适应，当宽度不够时，存在显示不全问题，如图 ![](image-3.png)
2. 将取消引用和查看引用邮件功能，fab 按钮重构为 button 方式，不再使用 fab 展开
3. 增加向上展开为整个高度的功能，允许将回复组件展开为整个高度，方便用户编写回复

## 优化选择模板功能

1. 模板可能有很多，需要支持按名称搜索
2. 用户确认后，才开始应用模板
3. 模板支持预览查看
4. 当用户选中模板后，需要提取里面简单变量，用户可直接修改变量的值

模板选择的布局要求如下:
- 左侧是模板列表，顶部支持按名称搜索
- 右侧是模板的变量修改区，在新建模板时，需要从模板中提取变量，方便后期应用，减少每次都重复解析，这部分逻辑要修改后端 D:\Develop\Personal\UzonMail\src\api\UZonMailDB\SQL\Core\Templates\EmailTemplate.cs 数据表定义
- 当检测到存在变量时，右侧显示 input 让用户修改，对于是 js 变量的情况，则自动运行一次，然后将结果更新到 input 中，对于 js 变量，还允许用户手动刷新或者输入来更新结果


## 相关源码

1. D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\