# 前端项目规范

## 项目结构与模块组织

基于 Quasar、Vue 3、TypeScript 和 Bun 构建。

**目录结构**

应用代码位于 `src/` 下，包含以下模块：

- `api/` 存放 HTTP 客户端
- `boot/` 初始化应用服务
- `components/` 存放跨页面或全局复用的组件
- `compositions/` 存放跨页面或全局复用的 Vue 3 组合式 API
- `layouts/` 定义页面外壳
- `pages/` 存放路由级页面，页面私有组件和 composable 默认随页面放置
- `router/` 管理导航
- `stores/` 存放 Pinia 状态
- `utils/` 存放共享工具
- `public/` 存放静态资源
- `assets/` 存放源码资源，如图片、字体等
- `test/vitest/` 存放 Vitest 测试和辅助代码
- `test/playwright/` 存放 Playwright 端到端测试和辅助代码
- `test/cypress/` 存放 Cypress 组件测试的辅助代码，组件规格随源码放置

**模块组织**

- 路由级页面按路由层级组织目录结构，保存到 `src/pages/` 目录下
- 子目录使用 camelCase 命名风格; 入口组件为 `${PageName}Index.vue`, 使用 PascalCase 命名
- 页面内组件和 composable 放到对应页面目录下, components 目录还可以嵌套存在 components 和 compositions 目录
- 仅与具体业务无关的公共组件和全局复用的 composable，放到 `src/components/` 和 `src/compositions/` 目录中
- 页面入口组件中，不包含具体业务逻辑，仅对所有的组件和 composable 进行初始化和聚合
- 页面中不使用 q-page 作为根元素，已经在 layout 中使用了 q-page

## 代码风格

TS 中，使用 `as const` 定义常量, 禁止使用字符串联合类型，示例如下：

```TypeScript
  // 定义状态常量, 代替枚举
const Status = {
  Pending: 'PENDING',
  Fulfilled: 'FULFILLED',
  Rejected: 'REJECTED',
  } as const

// 定义类型
type Status = typeof Status[keyof typeof Status]
```

## 函数位置与回调边界

- 函数应声明在能够完整承担其职责的最窄作用域中，并尽量靠近首次直接调用位置；不要为了让页面集中展示所有动作而将实现提升到更外层
- 若函数仅被一个页面私有组件或 composable 使用，且由该组件或 composable 决定调用时机和业务语义，则函数应内聚在该组件或 composable 中
- 禁止纯透传回调：不要在外层声明业务函数后，仅通过 `Actions`、`Callbacks` 对象或单独参数传入，再原样赋给 `onClick`、事件监听器或其它接口；改成单独传入函数也不能解决职责错位
- 是否传入函数取决于调用方是否需要选择行为：固定业务行为由被调用模块实现；只有调用方需要提供可替换算法、策略或能力时，才使用函数参数
- 页面私有 composable 可以直接使用稳定的 router、store、API 和 dialog 依赖；优先传入必要的数据、ref 或配置，不要让页面组装整套业务动作
- 若被调用模块必须修改调用方私有状态，可以传入一个职责明确的最小能力回调；不要因此引入覆盖整个模块操作面的回调集合
- 通用基础设施的策略参数、Vue 组件的 props/emits、框架事件回调，以及确有多种实现的依赖接口，不受纯透传限制。例如 `useQTable` 的 `onRequest` 是由调用方提供查询策略，属于合理的函数参数
- 合理的一次性回调应内联或紧邻调用位置声明；当框架可能传入额外参数时，使用箭头函数显式转发所需参数，避免依赖隐含的签名兼容
- Vue 模板直接绑定 `@click="handler"` 时，处理函数会收到点击事件或组件发出的参数。业务函数使用可选参数或默认值时，模板应显式调用，如工具栏使用 `@click="onImportExcel()"` 读取当前分组，分组右键菜单使用 `() => onImportExcel(group.id)` 传入目标分组。默认值只在参数为 `undefined` 时生效。此类回归测试应触发实际组件事件，并核对请求字段的值和类型。
- 若函数内聚后使组件或 composable 同时承担多个无关职责，应继续按业务关注点拆分模块，而不是恢复为大量回调注入

```TypeScript
// 不推荐：页面只声明动作，再由 composable 原样转交
/** 在页面层打开报告工作区。 */
async function onOpenReport(report: CalcReport): Promise<void> {
  await router.push(`/calc-report/${report.reportOid}/workspace`)
}

const { items } = useReportContextMenu({ open: onOpenReport })

// 推荐：菜单 composable 拥有固定的“打开报告”行为
/** 创建报告右键菜单并内聚菜单的固定业务行为。 */
export function useReportContextMenu() {
  const router = useRouter()

  /** 打开报告工作区。 */
  async function onOpenReport(report: CalcReport): Promise<void> {
    await router.push(`/calc-report/${report.reportOid}/workspace`)
  }

  const items = [{ name: 'open', label: t('calcWorkspace.openWorkspace'), onClick: onOpenReport }]
  return { items }
}
```

## 组件设计

- 将视图拆分为职责聚焦的子组件，每个组件只负责一个清晰关注点
- 保持组件之间低耦合
- 同类逻辑重复出现两次及以上时，提取为工具函数或 composable
- 若单个组件的职责多于 3 个时，应将其拆分为多个 composable
- 页面中的右键菜单应在单独的 composable 中实现
- vue 中使用 SFC 组件提升可读性，不要使用 JSX 或者字符串模板
- 分状态显示时，优先将每个状态拆分为单独的组件，精简父组件的逻辑

## 组件复用

1. 通用表格展示先读取 src/components/tableComponents/README.md，再以 src/components/tableComponents/tableExample.vue 为初始化模板，复用 src/compositions/qTableUtils
2. 右键或者弹出菜单，读取 src/components/contextMenu/README.md 使用说明进行复用
3. 若要使用弹窗，读取 src/components/lowCode/README.md 使用说明进行复用
4. 对于按钮，优先复用 `src/web/src/components/buttons/` 下实际存在的语义按钮组件；没有合适的语义按钮时使用 `CommonBtn`，不要在页面中直接新增 `q-btn`。
5. 将既有 `q-btn` 重构为 `CommonBtn` 时，若按钮内包含 `q-tooltip`，删除嵌套的 `q-tooltip`，并将提示内容通过 `CommonBtn` 的 `:tooltip` 属性传入。
6. `src/web/src/components/buttons/` 下的按钮组件已自动注册，在模板中直接使用，不需要手动导入。
7. `src/web/src/pages/login/loginIndex.vue` 中的登录按钮是保留原 `q-btn` 实现的明确例外。
8. 在开发功能时，优先复用 src/components/ 目录下的既有组件
9. 可跨页面复用的组件抽象到 src/components/ 目录下，对于页面内多次重复的组件，抽象到页面私有组件目录下

## Quasar 组件使用

- 采用 `dense` 样式，提高布局密度。 `<q-select dense options-dense>` q-select 需要同步设置 `options-dense`
- 边框采用 `outlined` 样式
- 避免在组件中使用 `q-separator`，而是使用 `q-mb-sm` 类，以保持一致的间距
- input 组件应设置 `hide-bottom-space` 类，以避免底部 hint 始终占位
- 优先使用 `./quasar-css-helper.md` 帮助类来调整样式

## 通用工具函数

通过工具函数定义于 src/utils/ 目录中。

- `src/utils/format.ts formatDate`：统一使用该函数格式化日期

## 数据请求与更新

1. 不要在 OnMounted 中请求所有数据，而是按需获取
2. 对于仅按钮、右键菜单回调时才需要的数据，在对应事件处理函数中请求
3. 当表格中只有一个数据项变化时，不要刷新整个表格，优先使用 `useQTable` 返回的 `addNewRow`、`updateExistOne`、`deleteRowById` 更新本地行

## 弹窗与反馈

弹窗的详细使用见文档 `src/components/lowCode/README.md`

- 表单弹窗优先使用 `src/components/lowCode`
- 长耗时操作使用 `notifyUntil` 包裹，以提供执行进度反馈
- 优先使用 `src/utils/dialog.ts` 中的提示工具，尤其是 `notifySuccess`、`notifyError`、`notifyWarning` 和 `confirmOperation`
- 需要原生 q-dialog 的复杂交互时, 使用 `src/components/lowCode/PopupDialogExample.vue` 模板定义成页面私有组件，然后在独立的 composable 组件中调用 `showComponentDialog` 函数显示弹窗
- 禁止在组件上使用 `v-model=` 来控制弹窗的显示与隐藏，而应使用 `showComponentDialog` 函数来显示弹窗
- 所有窗体的标题栏应复用 src/components/windowLike/TitleBar.vue
- 窗体内容应具备 `q-pa-sm` 类，以保持一致的内边距

## 组合式 API

- 按功能组织独立 composable，例如 `useSaveXxx`、`useDialogXxx` 或 `useTableXxx`
- 每个 composable 只聚焦一个职责
- 将相关状态和处理函数放在一起，例如 `onSaveXxx`、`isSaving`、`canSaveXxx`
- 解构 `const { xxx } = useXxx()` 时，暴露字段应保持精简；超过约 10 个字段时，优先拆分 composable，而不是包装返回值

## 命名

- 布尔状态使用 `is`、`can` 或 `has` 前缀
- 组件事件和动作处理函数使用 `on` 前缀
- 命名应直接表达意图，方便项目级检索

## UI 风格要求

- 总体风格为卡片式、响应式、无边框的视觉设计
- 优先使用 flex 布局
- 优先使用 Quasar 工具类，例如 `text-subtitle1`、`text-primary`、`row`、`col`, 若无必要，不使用自定义 css
- Tailwind 可用于新增布局、间距、响应式和小范围样式补充，存量页面保持现有 Quasar 优先的风格
- 添加自定义样式前，先保持与现有视觉语言一致
- vue 组件中使用 scss 语法, 不使用 plain css

## 页面设计

- 页面中的表格布局建议：表头左侧显示没有数据时的必要功能，如新增，上传等; 表头右侧显示搜索; 其它功能通过表格行的右键菜单来实现，对于重复性的操作，要支持多选

## vue 语法补充

- 使用 `defineModel<TContextValue[]>({default: () => []})` 定义 v-model:xxx 双向属性，xxx 为属性名

## Vue 自动引入

前端在 `quasar.config.ts` 中通过 `unplugin-auto-import/vite` 自动引入 `vue`、`vue-router`、`pinia` 和 `quasar` 的常用 API。在 `.vue` 和 TypeScript 代码中使用这些来源的函数时，不需要再手动添加 import，例如 `ref`、`computed`、`watch`、`onMounted`、`useRouter`、`useRoute`、`defineStore`、`useQuasar` 等。

组件按需引入由 `unplugin-vue-components/vite` 负责，并配置了 `ElementPlusResolver()` 和 `QuasarResolver()`。在 Vue 模板中使用 Element Plus 或 Quasar 组件时，不需要手动导入组件，例如 `<ElButton>`、`<ElForm>`、`<QBtn>`、`<QTable>` 等。

项目本地组件、业务 composable、工具函数、API 方法和 store 实例仍应按实际路径显式导入，除非已在 `quasar.config.ts` 中加入对应的自动导入规则。

## vue 响应式

- 禁止使用 `reactive` 函数，使用 `ref` 代替

## 国际化与多语言

- 使用 src\i18n\helpers.ts 中的 t 函数进行多语言翻译
- 多语言字段名按模块、页面、组件组织，例如 `loginPage.title`、`routes.title`、`components.tableExample.title` 等。
- 禁止读取、编辑 `src/i18n/locales/` 目录下的文件，新增、更新、删除多语言字段应使用 `scripts/upsert_i18n.js` 脚本完成
- 单条更新：`bun run i18n:upsert -- --key loginPage.title --zh-CN "标题" --en-US "Title"`
- 批量更新： `bun run i18n:upsert -- --pair loginPage.title "标题" "Title" --pair loginPage.subtitle "副标题" "Subtitle"`，每个 `--pair` 的参数顺序固定为 key、中文、英文
- 批量删除：`bun run i18n:upsert -- --delete loginPage.title --delete loginPage.subtitle`，不存在的 key 会被忽略，`--delete` 不与新增或更新参数混用
- 对于 q-table 中的 columns 定义，使用 computed 函数返回，以支持多语言切换
- 在定义多语言时，对于特殊符号：`{,},@,$,|` 需要使用 Literal interpolation 方式来定义，如 `{address: "{account}{'@'}{domain}"}`

## 构建、测试与开发命令

- `bun install`：使用固定的 Bun 包管理器安装依赖。
- `bun run dev`：启动 Quasar 开发服务器。
- `bun run build`：使用 `quasar build` 构建生产版本。
- `bun run lint`：对 `.js`、`.ts` 和 `.vue` 文件运行 ESLint。
- `bun run typecheck`：检查 TypeScript 编译诊断。
- `bun run test:unit`：以监听模式运行 Vitest。
- `bun run test:unit:ci`：为 CI 单次运行 Vitest。
- `bun run test:component:ci`：运行 Cypress 组件测试。

## 代码风格与命名约定

遵循现有 Vue 单文件组件和 TypeScript 风格。Prettier 配置为不使用分号、使用单引号、`printWidth: 120`、不使用尾随逗号，并为箭头函数参数添加括号。ESLint 强制执行 Vue、Quasar 和 TypeScript 推荐规则，包括 TypeScript 类型使用 type-only import。文件、函数和 ref 使用描述性业务命名；布尔值优先使用 `is*`、`has*` 或 `should*`，事件回调使用 `on*`，例如 `onCancelClick`。

## 项目测试

单元测试使用 Vitest，组件测试使用 Cypress，端到端测试使用 Playwright Test。Vitest 匹配 `src/**/*.vitest.{test,spec}.*`、`test/vitest/__tests__/**/*.{test,spec}.*` 和仓库根目录 `tests/UzonMail.Web/` 下的测试。Cypress 组件规格放在 `src/` 下，使用 `.cy.ts`。Playwright 规格放在 `test/playwright/` 下，使用 `.spec.ts`。行为变更需要新增或更新聚焦的回归测试，辅助代码放在对应工具的测试目录。

## 端到端（E2E）测试

- 常规改动按需运行类型检查、单元测试或构建。关键交互、布局风险、真实接口联调、其他检查难以确认的问题或用户明确要求时，做实际页面测试，仅覆盖受影响场景。
- 前端的启动、重启和关闭由用户负责。测试只连接已运行的前端。
- 后端健康且代码未修改时直接复用。后端不可用或代码有修改时，在仓库根目录运行 `pwsh -NoProfile -File ./scripts/debug-backend.ps1 refresh`。后端就绪后再运行依赖它的测试。启动失败时查看日志，成功启动的实例保留供调试。
- 服务就绪后，在 `src/web` 运行 `bun run test:e2e` 进行有界面测试，或运行 `bun run test:e2e:ci` 进行无界面测试。用 `bun run test:e2e --grep "用例名称"` 验证特定场景。
- 从 `test/playwright/support/fixtures.ts` 导入 `test`。登录后场景用 `authPage` 恢复真实 API 登录会话，直接请求 API 时可用 `authSession.token`。登录表单和匿名路由守卫场景用 `page`。凭据和会话仅用于测试进程和页面，避免出现在日志、报告或截图中。
- 交互检查可使用 Playwright MCP。验证受影响的布局时检查桌面和窄窗口，截图等产物放在 `.quasar/` 下。

## 配置与安全说明

运行时配置示例位于 `public/app.config.json` 和 `src/config/`。不要提交密钥、令牌或特定环境凭据。API 和 SignalR 变更在合并前应与后端契约保持一致。
