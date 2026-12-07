# 自托管 TinyMCE 富文本编辑器

此目录提供独立的 GPL-2.0-or-later 编辑页面。Metarill 的宿主只通过浏览器消息传递 HTML 和将要上传的文件，登录信息留在宿主。编辑器可以单独嵌入其他 Web 应用。

- TinyMCE Community 8.10.2，版权归 Ephox Corporation DBA Tiny Technologies, Inc.。本地安装只复制 npm 官方包资源，保留其 license.md 和 notices.txt。
- 本目录 COPYING 为 GNU GPL 第 2 版全文。编辑器接口和页面源码就在本目录。TinyMCE 8.10.2 的[完整开发发行包及对应源码](https://www.tiny.cloud/get-tiny/self-hosted/)可公开获取。
- zh-CN.js 采用 TinyMCE 8 社区简体中文，来自 [tinymce-i18n 26.11.2](https://www.npmjs.com/package/tinymce-i18n/v/26.11.2) 的 `langs8/zh-CN.js`。版权归 Tiny Technologies, Inc.，按 TinyMCE 同一许可分发。SHA-256 为 `669e9e0d8a36c0b401150f0ded6137a4449ccb11efa4af1a997af1b93a0d215b`。
- 安装时执行 `npm ci`；禁用 npm 生命周期时，再执行 `npm run prepare:rich-text`。Web 运行时从部署本身读取静态资源。

嵌入时指向 editor.html，使用片段标识一次编辑会话。来自父窗口的 `load` 消息接收 HTML。编辑后，子窗口在名称属性中提供当前会话的 HTML 快照，并以 `draft` 通知宿主。上传通过 `upload` 请求交由父窗口，然后接受同编号 `upload-progress` 和 `upload-result`。双方通过固定来源及窗口引用验证消息。
