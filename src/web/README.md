# UZon Mail (uzon-mail)

A app for sending emails

## Install the dependencies

Use Node.js 22.22+ on the 22.x line or Node.js 24 LTS, and Bun 1.3.13.

```bash
bun install
```

### Start the app in development mode (hot-code reloading, error reporting, etc.)
```bash
quasar dev
```


### Lint the files
```bash
bun run lint
```



### Build the app for production
```bash
quasar build
```

### Customize the configuration
See [Configuring quasar.config](https://quasar.dev/quasar-cli-vite/quasar-config-file/).

## 本地 E2E 配置

Playwright 使用本机安装的 Microsoft Edge，在独立的测试会话中运行。本地默认值定义在 [dev.config.ts](./test/playwright/dev.config.ts)。

| 环境变量 | 用途 | 默认值 |
| --- | --- | --- |
| `UZONMAIL_E2E_BASE_URL` | 前端地址 | `http://localhost:9000` |
| `UZONMAIL_E2E_API_URL` | 后端 API 基础地址 | `http://localhost:22345/api/v1` |
| `UZONMAIL_E2E_USER_ID` | 登录账号 | 后端公开的初始化账号 |
| `UZONMAIL_E2E_PASSWORD` | 登录密码 | 后端公开的初始化密码 |

使用自定义地址或账号时，设置需要覆盖的环境变量，或将对应的 `变量名=值` 写入 Git 忽略的 `src/web/.env.local.e2e` 文件。在 `src/web` 中运行以下命令加载该文件。

```bash
bun --env-file=.env.local.e2e run test:e2e
```

后端健康接口 `GET /api/v1/health` 在启动就绪时返回 `200 Healthy`。调试脚本在后端就绪后输出实际健康地址、进程 PID 和日志路径。脚本的前置条件和故障排查见 [后端调试](../../scripts/README.md#后端调试)。


## Docker 容器远程开发

``` bash
cd ui-src
docker compose up -d
# 第一次需要安装依赖
docker exec -it uzon-mail-dev bun install && bun run dev
# 第二次启动
docker exec -it uzon-mail-dev bun run dev
```


## quasar 升级

### bun

参考 https://quasar.dev/start/upgrade-guide#with-quasar-cli
``` bash
# 安装 cli
bunx @quasar/cli

# 检查包
bunx @quasar/cli upgrade

# 开始升级
bunx @quasar/cli upgrade --install
```
