# 优化对话时间线

## 移除简要邮件中正文的右键菜单

1. 在 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\conversationTimeline\TimelineMessage.vue 中，是在摘要邮件的正文中右键触发功能，但是这个操作有点不符合用户习惯，将功能重构到邮件的功能区。
2. 将展开和折叠邮件的图标更换成合适的更形象的图标

## 优化回复组件逻辑

1. 在 D:\Develop\Personal\UzonMail\src\web\src\pages\receivingManager\components\ReplyComposer.vue 中，当组件是最大化时，“收起回复” 应恢复了原始的回复区域大小。
2. 折叠到最小回复时，应显示回复的主题，方便用户快速识别回复内容。
3. 当用户回复某个邮件时，该邮件应显示一个 spinner，让用户知道这个邮件正在被回复，可以使用 `<q-spinner-comment color="primary" size="2em" />` 并设置 tooltip。

## 优化插入模板功能

优化如图所示：![](image-4.png)

1. 左侧列表应有列表边框，方便用户识别。
2. 右侧变量输入区域，仅在选中模板且模板有变量时显示
3. 预览模板采用独立的弹窗显示，不再既有界面显示，右侧仅显示变量输入区域
4. 模板的预览在模板列表右侧，新增一个按钮来实现
5. 右侧的变量输入区域应使用 `q-card` 等容器组件包裹，并设置 title，方便用户知道右侧的作用是什么