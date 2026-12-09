<template>
	<view>
		<uni-nav-bar title="导入银行流水" left-icon="left" fixed statusBar :border="false" @clickLeft="$yzp.back" />
		<view class="import-page">
			<view class="intro">
				<text class="title">民生银行交易明细</text>
				<text class="description">选择银行导出的 XLSX 文件，核对账户与收支后导入。支持一次选择多个年度文件。</text>
			</view>
			<view class="file-area">
				<button type="primary" :disabled="busy" @click="chooseFiles">{{files.length ? '重新选择文件' : '选择 Excel 文件'}}</button>
				<text class="muted">最多 50 个文件，总大小不超过 50 MB</text>
			</view>
			<view v-if="files.length" class="selected-files">
				<text v-for="(file, index) in files" :key="index" class="file-name">{{file.name}}</text>
			</view>
			<view v-if="error" class="message error">{{error}}</view>
			<view v-if="busy" class="message">{{loadingText}}</view>
			<view v-if="result">
				<view class="summary">
					<view><text class="metric-label">{{result.imported ? '本次新增' : '待新增'}}</text><text class="metric-value">{{result.newCount}}</text></view>
					<view><text class="metric-label">重复跳过</text><text class="metric-value">{{result.duplicateCount}}</text></view>
					<view><text class="metric-label">原文件收入合计</text><text class="metric-value amount">{{money(result.credit)}}</text></view>
					<view><text class="metric-label">原文件支出合计</text><text class="metric-value amount">{{money(result.debit)}}</text></view>
				</view>
				<view v-if="result.imported" class="message success">导入完成。新增 {{result.newCount}} 笔，跳过 {{result.duplicateCount}} 笔重复流水。</view>
				<view v-if="result.errors.length" class="message error">
					<text class="message-title">校验未通过，本次不会写入数据</text>
					<text v-for="(item, index) in result.errors" :key="index" class="message-line">{{item}}</text>
				</view>
				<view v-if="result.warnings.length" class="message warning">
					<text class="message-title">历史余额核对提示</text>
					<text v-for="(item, index) in result.warnings" :key="index" class="message-line">{{item}}</text>
					<text class="message-line">导入保留原文件金额与余额，不自动补造缺失记录。</text>
				</view>
				<scroll-view scroll-x class="table-scroll">
					<view class="file-table">
						<view class="table-row table-head"><text>文件 / 账户</text><text>交易范围</text><text>笔数</text><text>收入</text><text>支出</text></view>
						<view v-for="(item, index) in result.files" :key="index" class="table-row">
							<view><text class="file-title">{{item.fileName}}</text><text class="account-name">{{item.account.name}}</text><text class="account-name">{{item.account.bankName}} · {{item.account.accountNo}} · {{item.account.currency}}</text></view>
							<view><text class="message-line">{{item.startTime}}</text><text class="message-line">至 {{item.endTime}}</text></view>
							<text>{{item.count}}</text><text class="number">{{money(item.credit)}}</text><text class="number">{{money(item.debit)}}</text>
						</view>
					</view>
				</scroll-view>
				<view class="actions">
					<button v-if="!result.imported" :disabled="busy" @click="preview">重新校验</button>
					<!-- 全部重复也允许确认，由服务端重新核验最终状态。 -->
					<button v-if="!result.imported" type="primary" :disabled="busy || !previewReady" @click="confirmImport">确认导入 {{result.newCount}} 笔</button>
					<button v-else type="primary" @click="viewTransactions">查看银行流水</button>
				</view>
				<text class="footnote">重复流水会自动跳过，已手工修改的记录不会被原文件覆盖。</text>
			</view>
		</view>
	</view>
</template>

<script>
const bankScopeEvents = ['onChangeProject', 'onLoginLoadTop', 'onLogout'];

/** 只把能完整展示的回执交给模板。原金额字段按原方式展示。 */
function isBankImportResult(result) {
	return typeof result?.imported === 'boolean' && Array.isArray(result.errors) && Array.isArray(result.warnings)
		&& Array.isArray(result.files) && result.files.every(item => item?.account && typeof item.fileName === 'string')
		&& [result.newCount, result.duplicateCount].every(count => Number.isSafeInteger(count) && count >= 0);
}

export default {
	data() {
		return { files: [], result: null, busy: false, previewReady: false, error: '', loadingText: '' };
	},
	created() {
		this._bankScopeChanged = () => {
			this.$yzp.resetOriginalDetailRequests(this);
			this._bankScope = this.$yzp.captureOriginalDetailContext(this);
			this._bankPicker = null;
			this.replaceImportFiles([]);
		};
		this._bankScopeChanged();
		for (const event of bankScopeEvents) uni.$on(event, this._bankScopeChanged);
	},
	onShow() { this.ensureImportScope(); },
	onUnload() { this.disposeBankImport(); },
	beforeUnmount() { this.disposeBankImport(); },
	methods: {
		/** 离开时废弃原文件、待确认和回执，不能把原批次延续到另一个工作区。 */
		disposeBankImport() {
			if (!this._bankScopeChanged) return;
			for (const event of bankScopeEvents) uni.$off(event, this._bankScopeChanged);
			this._bankScopeChanged = this._bankScope = this._bankPicker = null;
			this.$yzp.resetOriginalDetailRequests(this);
			this.replaceImportFiles([]);
		},
		ensureImportScope() {
			if (this._bankScope?.()) return true;
			this._bankScopeChanged?.();
			return false;
		},
		replaceImportFiles(files) {
			this._bankReview = this._bankConfirmation = this._bankRequest = null;
			this.files = files; this.result = null; this.error = ''; this.busy = this.previewReady = false;
		},
		// H5 保留 File 对象。新选择作废原预览及其确认框。
		chooseFiles() {
			if (!this.ensureImportScope() || this.busy) return;
			// #ifdef H5
			const context = this._bankScope;
			const picker = this._bankPicker = Symbol();
			const input = document.createElement('input');
			input.type = 'file'; input.multiple = true; input.accept = '.xlsx';
			// 挂载到文档后再打开选择器，兼容浏览器和原生文件选择流程。
			input.style.display = 'none';
			document.body.appendChild(input);
			input.addEventListener('cancel', () => input.remove(), { once: true });
			input.onchange = () => {
				input.remove();
				if (this._bankPicker !== picker || !context() || this.busy) return;
				this._bankPicker = null;
				const files = Array.from(input.files || []);
				this.replaceImportFiles(files);
				if (!files.length) return;
				if (files.length > 50 || files.reduce((sum, file) => sum + file.size, 0) > 50 * 1024 * 1024) {
					this.error = '请选择不超过 50 个文件，总大小不超过 50 MB'; this.files = []; return;
				}
				this.preview();
			};
			input.click();
			// #endif
			// #ifndef H5
			uni.showModal({content: '请在浏览器后台导入银行 Excel 文件', showCancel: false});
			// #endif
		},
		// 多文件使用 multipart 提交，沿用后台登录态；不手工设置 multipart 边界。
		async request(action, files) {
			const loginStateId = uni.getStorageSync('loginStateId');
			if (!loginStateId) { this.$yzp.goLoginWithRedirect(); throw new Error('请先登录'); }
			const form = new FormData();
			files.forEach(file => form.append('files', file, file.name));
			const response = await fetch(getApp().globalData.environment.base_url + '/admin/custom/bank_transaction/' + action, {
				method: 'POST', headers: {loginStateId}, body: form
			});
			if (!response.ok) throw new Error('请求失败，请稍后重试（' + response.status + '）');
			return response.json();
		},
		/** 文件和上下文取自这次预览，旧请求的完成回调也不能释放当前操作。 */
		async runImportRequest(action, files, context) {
			const request = this._bankRequest = Symbol();
			const importing = action === 'import';
			this.busy = true; this.error = '';
			this.loadingText = importing ? '正在导入，请稍候…' : '正在解析文件并核对收支…';
			try {
				const payload = await this.request(action, files);
				if (this._bankRequest !== request || !context()) return;
				const result = payload?.data;
				const valid = isBankImportResult(result);
				if (payload?.code !== 200) {
					// 确认失败时仍展示服务器返回的原文件与行号，不接受失败回执中的成功标识。
					if (valid && !result.imported) this.result = result;
					throw new Error(payload?.msg || '请求失败');
				}
				if (!valid || result.imported !== importing || importing && result.errors.length)
					throw new Error(importing ? '导入结果未确认，请重新校验。' : '预览结果不完整，请重新校验。');
				this.result = result;
				if (!importing && !result.errors.length) {
					this._bankReview = { files, context };
					this.previewReady = true;
				}
			} catch (error) {
				if (this._bankRequest === request && context())
					this.error = error.message || (importing ? '导入失败，请重新校验后重试' : '预览失败');
			} finally {
				if (this._bankRequest === request) {
					this._bankRequest = null;
					if (context()) this.busy = false;
					else this.ensureImportScope();
				}
			}
		},
		// 重新校验前清除旧结果与旧确认。确认回调只能引用当前预览。
		preview() {
			if (!this.ensureImportScope() || this.busy || !this.files.length) return;
			this._bankReview = this._bankConfirmation = null;
			this.previewReady = false; this.result = null;
			return this.runImportRequest('preview', this.files.slice(), this._bankScope);
		},
		// 有余额断点时沿用原提示。提交只发送确认框对应的原始文件，不从当前文件输入重新取值。
		confirmImport() {
			if (!this.ensureImportScope() || this.busy || !this.previewReady || this._bankConfirmation) return;
			const review = this._bankReview;
			const confirmation = this._bankConfirmation = Symbol();
			const finish = () => {
				if (this._bankConfirmation === confirmation) this._bankConfirmation = null;
			};
			uni.showModal({title: '确认导入', content: this.result.warnings.length
				? '存在历史余额核对提示，是否仍按原文件导入 ' + this.result.newCount + ' 笔流水？'
				: '将导入 ' + this.result.newCount + ' 笔流水，重复记录自动跳过。',
				success: modal => {
					if (this._bankConfirmation !== confirmation) return;
					finish();
					if (!modal.confirm || !this.ensureImportScope() || !review.context() || this._bankReview !== review || this.busy) return;
					this._bankReview = null;
					this.previewReady = false;
					return this.runImportRequest('import', review.files, review.context);
				}, complete: finish
			});
		},
		// 仅格式化服务端返回的金额用于展示，入库计算保留十进制精度。
		money(value) { return Number(value || 0).toLocaleString('zh-CN', {minimumFractionDigits: 2, maximumFractionDigits: 2}); },
		// 导入成功后进入标准流水列表，可继续筛选和维护。
		viewTransactions() {
			if (this.ensureImportScope())
				uni.redirectTo({url: '/pages/yzp/bank_transaction-list-2096805771277705217'});
		}
	}
};
</script>

<style scoped>
.import-page{max-width:1180px;margin:0 auto;padding:30px 24px 48px;color:#202a35}
.intro{margin-bottom:24px}.title{display:block;font-size:24px;font-weight:600;margin-bottom:10px}.description,.muted,.footnote{font-size:14px;color:#687684;line-height:1.7}
.file-area{display:flex;align-items:center;gap:20px;padding:24px;background:#f4f7fa;border:1px dashed #b9c8d6;border-radius:6px}.file-area button{margin:0;font-size:14px}
.selected-files{display:flex;flex-wrap:wrap;gap:10px;margin:16px 0}.file-name{padding:5px 12px;background:#edf2f6;border-radius:3px;font-size:13px}
.summary{display:grid;grid-template-columns:repeat(4,1fr);gap:24px;padding:26px 0;border-bottom:1px solid #e3e8ed;margin-bottom:20px}.metric-label{display:block;font-size:13px;color:#687684;margin-bottom:8px}.metric-value{font-size:30px;font-weight:600;font-variant-numeric:tabular-nums}.metric-value.amount{font-size:24px}
.message{padding:14px 16px;margin:16px 0;background:#f2f5f8;font-size:14px;line-height:1.8;border-radius:4px}.error{background:#fff1f0;color:#a92c28}.warning{background:#fff8e6;color:#82601b}.success{background:#edf7f0;color:#246c42}.message-title{font-weight:600;display:block;margin-bottom:6px}.message-line{display:block}
.file-table{min-width:940px}.table-row{display:grid;grid-template-columns:minmax(280px,2fr) 190px 65px 140px 140px;gap:16px;align-items:center;padding:18px 16px;border-bottom:1px solid #e6eaee;font-size:14px}.table-head{background:#f4f7fa;font-size:13px;color:#5e6c79;padding-top:12px;padding-bottom:12px}.file-title{display:block;font-weight:600;margin-bottom:5px}.account-name{display:block;color:#73808d;font-size:12px;line-height:1.7}.number{font-variant-numeric:tabular-nums;text-align:right}
.actions{display:flex;justify-content:flex-end;gap:12px;margin:26px 0 12px}.actions button{margin:0;font-size:14px}.footnote{display:block;text-align:right}
@media(max-width:700px){.import-page{padding:20px 14px}.summary{grid-template-columns:repeat(2,1fr);gap:20px}.file-area{align-items:flex-start;flex-direction:column;gap:12px}.metric-value.amount{font-size:20px}.title{font-size:21px}}
</style>
