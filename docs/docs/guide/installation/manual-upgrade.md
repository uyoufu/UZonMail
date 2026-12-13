---
title: 手动升级
icon: server
order: 8
description: 宇正群邮邮件群发软件手动升级教程，详细介绍如何手动升级宇正群邮，适用于开源邮件群发、邮件营销软件用户，助力企业和个人高效管理和升级最好用的邮件群发软件。
permalink: /guide/installation/manual-upgrade
---

本节将介绍如何对宇正群邮进行手动升级。

## 发现新版本

有以下两个方式可以获取新版本信息：

1. 当使用管理员第一次登录时，会触发更新检查，若有更新，则会弹窗
2. 可以打开 [历史版本 | 宇正群邮](https://uzonmail.uzoncloud.com/versions.html) 查看最新版本

## 更新步骤

1. 关闭宇正群邮
2. 备份 `appsettings.Production.json` 文件。服务器版本位于根目录，桌面端位于 `service` 目录
3. 从[历史版本 | 宇正群邮](https://uzonmail.uzoncloud.com/versions.html) 中下载最新版本并解压到原安装目录进行覆盖
4. 还原 `appsettings.Production.json` 文件

## 切换到离线授权

升级前为已有付费授权换发 UzonServer 激活码。部署先启用 UzonServer 签发，再通过 `LicenseSigning:PublicKeys:<kid>` 配置相应的验签公钥，值为 DER SubjectPublicKeyInfo 的 Base64。系统管理员升级后在「系统设置 → 软件授权」中输入新码。

首次激活和主动解绑需要联网。激活后可离线使用至许可证到期。后台解绑立即释放设备名额，已签发的许可证继续有效至原到期日。备份和恢复同一部署时请同时保留 `data/license` 中的设备标识、许可证和密钥目录。Windows 上许可证受原运行账户的 DPAPI 密钥保护。


> 桌面端在关闭软件后，直接覆盖即可, 若没有修改配置，可不用备份。


::: info

从 0.15.x 版本开始，`wwwroot/app.config.json` 中的 `baseUrl` 可以通过在 `appsettings.Production.json` 文件中添加 `BaseUrl` 进行设置, `wwwroot/app.config.json` 可以直接使用默认值即可。示例如下：

``` json
{
  ... 其它配置
  "BaseUrl": "https://uzonmail.uzoncloud.com:443"
}
```

:::
