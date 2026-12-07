# 本地开源富文本编辑器

2026-12-07 起，Metarill Web 参照 YZP V8 使用自托管 TinyMCE Community 8.10.2。本地加载编辑器、插件、皮肤和简体中文资源。原页保留 `sendRtf`、`onReceiveRtf`、编辑和预览交互。未编辑就退出时保留原始 HTML，编辑后回传最新内容。

编辑器为独立 Web 文档，依据 GPL-2.0-or-later 分发，主应用通过浏览器消息传递 HTML、文件和操作结果。许可、上游对应源码与固定中文资源见[编辑器声明](../frontend/metarill_uni_admin/static/rich-text/NOTICE.md)。

平台或生成项目执行 `npm ci` 后会从锁定 npm 依赖复制本地静态资源。若安装禁用生命周期，再执行 `npm run prepare:rich-text`，随后构建 Web。生成项目更新时，同步前端运行时和项目依赖，再重新构建。原 Cloud 部署配置和配置接口已经退役。

原图片上传仍使用 `/admin/sys/upload/uploadImage`。由宿主以原登录头与项目头发送 multipart 文件，编辑器接收上传结果。

## 验证

HBuilderX 5.38 导出实际 uni-app Web 工程成功。浏览器在子路径加载真实编辑器，确认中文菜单、原 HTML、修改回传及合成图片上传请求和回显，以及编辑器未访问外部站点。图片验证使用本机测试响应，真实部署上的上传与变更保存仍按原业务验收。全部 545 项前端测试通过，平台 API 严格构建通过。

更早版本的 Tiny Cloud 记录由[历史验收](testing/fixed-empty-tiny-cloud-web-v839.md)保留。

## 生成详情的富文本展示

Web 的原内嵌预览使用锁定版本的 DOMPurify 过滤进入页面的 HTML。原样式容器、预览／编辑按钮和普通格式及链接沿用。新窗口链接增加 noopener，事件属性、脚本及危险协议被清除。其它 uni-app 目标使用已有 rich-text 组件渲染。数据库保存、导入和传给编辑页的 HTML 继续使用原字段字节。
