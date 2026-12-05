<!-- 源自 YZP V8 原输入弹窗，Metarill 使用原详情请求封装隔离记录切换与迟到回调。 -->
<template>
  <yzp-popup v-if="request" ref="popup" type="center" :is-mask-click="false">
    <view class="yzp-button-input-dialog" role="dialog" aria-modal="true" :aria-label="dialog.title">
      <text class="yzp-button-input-title">{{ dialog.title }}</text>
      <scroll-view scroll-y class="yzp-button-input-body">
        <view v-if="lines.length" class="yzp-button-input-preview">
          <text v-for="(line, index) in lines" :key="index">{{ line }}</text>
        </view>
        <text v-if="confirmMsg" class="yzp-button-input-confirmation">{{ confirmMsg }}</text>
        <view v-for="field in fields" :key="field.key" class="yzp-button-input-field">
          <text class="yzp-button-input-label">{{ field.label }}{{ field.required ? '（必填）' : '' }}</text>
          <uni-data-checkbox v-if="field.type === 'checkbox'" v-model="values[field.key]" multiple mode="list"
            :localdata="field.options" :map="{ text: 'label', value: 'value' }"
            :disabled="busy" @change="clearFieldError" />
          <template v-else>
            <uni-easyinput v-model="values[field.key]" type="textarea" :disabled="busy" :maxlength="-1"
              :clearable="false" :placeholder="field.placeholder || ''" @input="clearFieldError" />
            <text class="yzp-button-input-count">{{ textLength(values[field.key]) }} / {{ field.maxLength }}</text>
          </template>
        </view>
        <text v-if="error" class="yzp-button-input-error" role="alert">{{ error }}</text>
      </scroll-view>
      <view class="yzp-button-input-actions">
        <button size="mini" :disabled="busy" @click="close">取消</button>
        <button v-if="needsPreview" size="mini" type="primary" :loading="busy" :disabled="busy"
          @click="prepare">重新预览</button>
        <button v-else size="mini" :type="buttonType" :loading="busy" :disabled="busy"
          @click="submit">确认</button>
      </view>
    </view>
  </yzp-popup>
</template>

<script>
import yzp from '@/common/yzp_runtime/yzp-runtime';

const gateway = '/admin/sys/config_button/';

export default {
  data() {
    return {
      request: null, finish: null, isCurrent: null, send: null, dialog: {}, values: {}, lines: [], confirmMsg: '',
      previewToken: '', needsPreview: false, error: '', buttonType: 'primary', busy: false
    };
  },
  computed: {
    fields() {
      return this.dialog.fields || [];
    },
    hasCurrentRequest() {
      return Boolean(this.request && this.isCurrent?.());
    }
  },
  watch: {
    hasCurrentRequest(current) {
      // 同一详情的权限或按钮条件也会变化，原请求失效后释放弹窗和等待状态。
      if (!current && this.request) this.reset();
    }
  },
  methods: {
    /** 绑定点击时的记录 ID，禁止切换记录后把结果交给另一个详情。 */
    open(request, finish, buttonType, isCurrent, send) {
      if (this.request && !this.isCurrent?.()) this.reset();
      if (this.request || this.busy || !request.entityId || !isCurrent()) return;
      this.request = request;
      this.finish = finish;
      this.isCurrent = isCurrent;
      this.send = send;
      this.buttonType = buttonType;
      this.prepare();
    },
    prepare() {
      if (this.busy || !this.request) return;
      if (!this.isCurrent()) { this.reset(); return; }
      const request = this.request;
      const active = () => this.request === request && this.isCurrent();
      this.busy = true;
      this.error = '';
      this.send({
        isCurrent: active,
        url: gateway + 'prepare_input', method: 'POST', data: this.request, sendSessionId: true,
        success: (res) => {
          if (!active()) return;
          if (res.code !== 200) {
            this.showPrepareError(res.msg);
            return;
          }
          if (res.data?.type === 'path') {
            this.finishAction(res);
            return;
          }
          if (!res.data?.dialog?.fields?.length) {
            this.showPrepareError('按钮弹窗配置无效');
            return;
          }
          this.setDialog(res.data.dialog);
          this.lines = res.data.lines || [];
          this.confirmMsg = res.data.confirmMsg;
          this.previewToken = res.data.previewToken || '';
          this.needsPreview = false;
          this.$nextTick(() => { if (active()) this.$refs.popup?.open(); });
        },
        fail: () => { if (active()) this.showPrepareError('加载弹窗失败，请重试'); },
        complete: () => { if (active()) this.busy = false; }
      });
    },
    /** 重新预览保留同一字段的输入，已撤下的选项从草稿移除。 */
    setDialog(dialog) {
      let removedChoice = false;
      const values = {};
      for (const field of dialog.fields) {
        const previous = this.values[field.key];
        if (field.type === 'checkbox') {
          const selected = Array.isArray(previous) ? previous : [];
          values[field.key] = selected.filter(value => field.options.some(option => option.value === value));
          removedChoice ||= selected.length !== values[field.key].length;
        } else {
          values[field.key] = typeof previous === 'string' ? previous : '';
        }
      }
      this.dialog = dialog;
      this.values = values;
      if (removedChoice) this.error = '可选项已更新，请重新确认勾选内容';
    },
    textLength(value) {
      return Array.from(value.trim()).length;
    },
    showPrepareError(message) {
      if (this.fields.length) {
        this.error = message;
      } else {
        this.reset();
        yzp.showErrorModal(message || '加载弹窗失败');
      }
    },
    clearFieldError() {
      if (!this.needsPreview) this.error = '';
    },
    submit() {
      if (this.busy || this.needsPreview || !this.fields.length) return;
      if (!this.isCurrent()) { this.reset(); return; }
      const values = {};
      for (const field of this.fields) {
        const value = this.values[field.key];
        if (field.type === 'checkbox') {
          if (field.required && !value.length) {
            this.error = '请选择' + field.label;
            return;
          }
          values[field.key] = [...value];
          continue;
        }
        const text = value.trim();
        if (field.required && !text) {
          this.error = '请填写' + field.label;
          return;
        }
        if (this.textLength(text) > field.maxLength) {
          this.error = field.label + '最多 ' + field.maxLength + ' 字';
          return;
        }
        values[field.key] = text;
      }
      this.busy = true;
      this.error = '';
      const data = { ...this.request, values };
      if (this.previewToken) data.previewToken = this.previewToken;
      const request = this.request;
      const active = () => this.request === request && this.isCurrent();
      this.send({
        isCurrent: active,
        url: gateway + 'execute', method: 'POST', data, sendSessionId: true, showLoading: false,
        success: (res) => {
          if (!active()) return;
          if (res.code === 200) {
            this.finishAction(res);
          } else {
            this.showSubmitError(res.msg);
          }
        },
        fail: () => { if (active()) this.showSubmitError('请求失败，请重试'); },
        complete: () => { if (active()) this.busy = false; }
      });
    },
    showSubmitError(message) {
      this.error = message || '执行失败，请重试';
      // 预览型操作失败后保留输入，下次确认必须使用重新读取的业务影响。
      if (this.previewToken) {
        this.previewToken = '';
        this.needsPreview = true;
      }
    },
    finishAction(result) {
      const finish = this.finish;
      this.reset();
      finish(result);
    },
    close() {
      if (this.busy) return;
      this.reset();
    },
    reset() {
      this.request = null;
      this.finish = null;
      this.isCurrent = null;
      this.send = null;
      this.busy = false;
      this.dialog = {};
      this.values = {};
      this.lines = [];
      this.confirmMsg = '';
      this.previewToken = '';
      this.needsPreview = false;
      this.error = '';
    }
  }
};
</script>

<style scoped lang="scss">
.yzp-button-input-dialog {
  box-sizing: border-box;
  width: min(90vw, 560px);
  background: $uni-white;
  color: $uni-main-color;
  border-radius: $uni-border-radius;
  padding: 20px;
}
.yzp-button-input-title, .yzp-button-input-label, .yzp-button-input-confirmation {
  display: block;
  margin-bottom: 8px;
}
.yzp-button-input-title {
  font-size: 17px;
  font-weight: 600;
  margin-bottom: 14px;
}
.yzp-button-input-body {
  max-height: 57vh;
  min-height: 120px;
}
.yzp-button-input-field + .yzp-button-input-field {
  margin-top: $uni-spacing-base;
}
.yzp-button-input-preview {
  display: flex;
  flex-direction: column;
  gap: 6px;
  background: $uni-bg-color;
  padding: 12px;
  margin-bottom: 12px;
  border-radius: $uni-border-radius;
  overflow-wrap: anywhere;
}
.yzp-button-input-count, .yzp-button-input-error {
  display: block;
  font-size: 12px;
  margin-top: 6px;
}
.yzp-button-input-count {
  text-align: right;
  color: $uni-secondary-color;
}
.yzp-button-input-error {
  color: $uni-error;
}
.yzp-button-input-actions {
  display: flex;
  justify-content: flex-end;
  gap: 8px;
  margin-top: 14px;
}
.yzp-button-input-actions button {
  margin: 0;
}
</style>
