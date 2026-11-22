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

右侧部分为设置单个标签的属性：

- 图标：设置标签的图标，用户可以从图标库中选择一个图标。
- 名称：设置标签的名称，用户可以自定义标签的名称。
- 颜色：选择标签的颜色，颜色组件不要使用 input 的 type="color"，而是使用 q-button 结合 q-color-picker 组件在 D:\Develop\Personal\UzonMail\src\web\src\components\ 中定义一个全局的颜色选择器，button 的颜色即为选中的颜色。

## 优化会话列表与会话timeline之间的动态变宽逻辑

当向左减少会话宽度时，头部的搜索和会话摘要的最小宽度大于 splitter 的宽度，导致部分显示不全，保持同步宽度，避免遮挡问题 ![遮挡截图](image.png)

## 重构 ConversationTimeline 模块

将其中的实现按功能或者领域拆分为不同的组件，减少 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\ConversationTimeline.vue 的复杂度，整个实现拆分到子目录中。



## 相关源码

1. D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\

