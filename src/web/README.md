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
