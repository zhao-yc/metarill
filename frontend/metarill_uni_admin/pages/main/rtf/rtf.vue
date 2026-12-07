<template>
 <view class="container">
  <rich-text v-if="action === 'review'" :nodes="rtf" />
  <view v-else class="page-body">
   <!-- #ifdef H5 -->
   <view v-if="message" class="editor-state" role="status">{{ message }}</view>
   <iframe v-if="editorUrl" :id="frameId" :src="editorUrl" title="富文本编辑"
    :class="['editor-frame', { 'editor-fullscreen': fullscreen }]" @load="sendContent" />
   <!-- #endif -->
  </view>
 </view>
</template>

<script>
// #ifdef H5
import { uploadRichTextImage } from '@/common/yzp_runtime/richTextEditor';
// #endif

export default {
 data() { return { action: 'review', rtf: '', editorUrl: '', frameId: '', message: '', fullscreen: false }; },
 onLoad(options) {
  this._alive = true;
  this._uploads = new Set();
  this._channel = this.getOpenerEventChannel();
  this.action = options.action === 'edit' ? 'edit' : 'review';
  this._receiveRtf = data => {
   if (!this._alive) return;
   this.rtf = typeof data?.data === 'string' ? data.data : '';
   this.sendContent();
  };
  this._channel.on('sendRtf', this._receiveRtf);
  if (this.action === 'review') {
   uni.setNavigationBarTitle({ title: '预览' });
   return;
  }
  // #ifdef H5
  this.openEditor();
  // #endif
 },
 /** 沿用退出回传协议。未编辑时直接保留原始 HTML，避免编辑器规范化触发写入。 */
 onUnload() {
  if (!this._alive) return;
  if (this.action === 'edit') {
   // #ifdef H5
   if (this.isCurrentEditor()) {
    try {
     const draft = JSON.parse(this.frameWindow()?.name || 'null');
     if (draft?.session === this._session && typeof draft.html === 'string') this.rtf = draft.html;
    } catch { /* 资源尚未加载时保留原内容。 */ }
   }
   // #endif
   this._channel.emit('onReceiveRtf', this.rtf);
  }
  this._alive = false;
  this._channel.off?.('sendRtf', this._receiveRtf);
  // #ifdef H5
  clearTimeout(this._loadTimer);
  if (this._messageHandler) window.removeEventListener('message', this._messageHandler);
  this._uploads.forEach(task => task?.abort?.());
  this._uploads.clear();
  // #endif
 },
 methods: {
  /** 非编辑模式不创建编辑器，回读始终通过原页面事件通道。 */
  sendContent() {
   // #ifdef H5
   if (this.isCurrentEditor()) this.sendToEditor('load', { html: this.rtf });
   // #endif
  },
  // #ifdef H5
  /** 解析真实 H5 部署基路径，在子目录部署时仍从同站点载入本地编辑器。 */
  openEditor() {
   this._identity = this.currentIdentity();
   this._session = Array.from(crypto.getRandomValues(new Uint32Array(4)), part => part.toString(16).padStart(8, '0')).join('');
   this.frameId = 'metarill-rtf-' + this._session;
   const editor = new URL('static/rich-text/editor.html', new URL(import.meta.env.BASE_URL || '/', document.baseURI));
   editor.hash = this._session;
   this._editorOrigin = editor.origin;
   this.message = '正在加载富文本编辑器…';
   this._messageHandler = event => this.receiveEditorMessage(event);
   window.addEventListener('message', this._messageHandler);
   this._loadTimer = setTimeout(() => {
    if (this.isCurrentEditor()) this.message = '本地富文本编辑器未就绪，请检查部署中的静态资源。';
   }, 30000);
   this.editorUrl = editor.href;
  },
  frameWindow() {
   return document.getElementById(this.frameId)?.contentWindow;
  },
  currentIdentity() {
   return JSON.stringify([uni.getStorageSync('loginStateId') || '', uni.getStorageSync('sysParams') || {}]);
  },
  isCurrentEditor() {
   return this._alive && Boolean(this._session) && this._identity === this.currentIdentity();
  },
  sendToEditor(type, data) {
   this.frameWindow()?.postMessage({ session: this._session, type, ...data }, this._editorOrigin);
  },
  /** 只接受本页编辑器的消息。上传仍由宿主附原认证头，请求地址不携带会话。 */
  receiveEditorMessage(event) {
   if (!this.isCurrentEditor() || event.origin !== this._editorOrigin ||
       event.source !== this.frameWindow() || event.data?.session !== this._session) return;
   const message = event.data;
   if (message.type === 'ready' || message.type === 'error') {
    clearTimeout(this._loadTimer);
    this.message = message.type === 'ready' ? '' : '本地富文本编辑器未就绪，请检查部署中的静态资源。';
   } else if (message.type === 'draft' && typeof message.html === 'string') {
    this.rtf = message.html;
   } else if (message.type === 'fullscreen') {
    this.fullscreen = message.enabled === true;
   } else if (message.type === 'upload' && Number.isSafeInteger(message.id) &&
              message.file instanceof Blob && typeof message.filename === 'string') {
    this.uploadImage(message);
   }
  },
  async uploadImage({ id, file, filename }) {
   const headers = { loginStateId: uni.getStorageSync('loginStateId') || '' };
   const selection = uni.getStorageSync('sysParams');
   if (selection) headers.sysParams = encodeURIComponent(JSON.stringify(selection));
   const send = (type, data) => {
    if (this.isCurrentEditor()) this.sendToEditor(type, { id, ...data });
   };
   try {
    const url = await uploadRichTextImage(file, filename, progress => send('upload-progress', { progress }), {
     baseUrl: getApp().globalData.environment.base_url, headers,
     uploadFile: options => uni.uploadFile(options), isCurrent: () => this.isCurrentEditor(),
     onStart: task => this._uploads.add(task), onComplete: task => this._uploads.delete(task)
    });
    send('upload-result', { url });
   } catch (error) {
    send('upload-result', { error: error.message });
   }
  }
  // #endif
 }
};
</script>

<style>
.editor-frame { display: block; width: 100%; height: 600px; border: 0; }
.editor-fullscreen { position: fixed; inset: 0; height: 100%; z-index: 9999; }
.editor-state { padding: 16px; background: #fff8e8; color: #8a6824; }
</style>
