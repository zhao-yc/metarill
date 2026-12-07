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
					<button v-if="!result.imported" type="primary" :disabled="busy || result.errors.length > 0" @click="confirmImport">确认导入 {{result.newCount}} 笔</button>
					<button v-else type="primary" @click="viewTransactions">查看银行流水</button>
				</view>
				<text class="footnote">重复流水会自动跳过，已手工修改的记录不会被原文件覆盖。</text>
			</view>
		</view>
	</view>
</template>

<script>
export default {
	data() {
		return { files: [], result: null, busy: false, error: '', loadingText: '' };
	},
	methods: {
		// H5 直接保留 File 对象，预览和确认上传同一份原始文件，不在浏览器解析金额。
		chooseFiles() {
			// #ifdef H5
			const input = document.createElement('input');
			input.type = 'file'; input.multiple = true; input.accept = '.xlsx';
			// 挂载到文档后再打开选择器，兼容浏览器和原生文件选择流程。
			input.style.display = 'none';
			document.body.appendChild(input);
			input.addEventListener('cancel', () => input.remove(), { once: true });
			input.onchange = () => {
				this.files = Array.from(input.files || []); this.result = null; this.error = '';
				input.remove();
				if (!this.files.length) return;
				if (this.files.length > 50 || this.files.reduce((sum, file) => sum + file.size, 0) > 50 * 1024 * 1024) {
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
		async request(action) {
			const loginStateId = uni.getStorageSync('loginStateId');
			if (!loginStateId) { this.$yzp.goLoginWithRedirect(); throw new Error('请先登录'); }
			const form = new FormData();
			this.files.forEach(file => form.append('files', file, file.name));
			const response = await fetch(getApp().globalData.environment.base_url + '/admin/custom/bank_transaction/' + action, {
				method: 'POST', headers: {loginStateId}, body: form
			});
			if (!response.ok) throw new Error('请求失败，请稍后重试（' + response.status + '）');
			const payload = await response.json();
			if (payload.data && Array.isArray(payload.data.files)) this.result = payload.data;
			if (payload.code !== 200) throw new Error(payload.msg || '请求失败');
			return payload.data;
		},
		// 重新校验前清除旧结果，网络失败时不能继续使用过期预览提交。
		async preview() {
			if (this.busy) return;
			this.busy = true; this.error = ''; this.result = null; this.loadingText = '正在解析文件并核对收支…';
			try { this.result = await this.request('preview'); }
			catch (error) { this.error = error.message || '预览失败'; }
			finally { this.busy = false; }
		},
		// 有余额断点时显式展示确认，提交端仍会重新校验和去重。
		confirmImport() {
			if (this.busy || !this.result || this.result.errors.length || this.result.imported) return;
			uni.showModal({title: '确认导入', content: this.result.warnings.length
				? '存在历史余额核对提示，是否仍按原文件导入 ' + this.result.newCount + ' 笔流水？'
				: '将导入 ' + this.result.newCount + ' 笔流水，重复记录自动跳过。',
				success: async modal => {
					if (!modal.confirm || this.busy) return;
					this.busy = true; this.error = ''; this.loadingText = '正在导入，请稍候…';
					try { this.result = await this.request('import'); }
					catch (error) { this.error = error.message || '导入失败，请重新校验后重试'; }
					finally { this.busy = false; }
				}
			});
		},
		// 仅格式化服务端返回的金额用于展示，入库计算使用 BigDecimal。
		money(value) { return Number(value || 0).toLocaleString('zh-CN', {minimumFractionDigits: 2, maximumFractionDigits: 2}); },
		// 导入成功后进入标准流水列表，可继续筛选和维护。
		viewTransactions() { uni.redirectTo({url: '/pages/yzp/bank_transaction-list-2096805771277705217'}); }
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
