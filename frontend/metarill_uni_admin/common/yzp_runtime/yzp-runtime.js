import { generationDownloadRequest, downloadGeneration } from './generationDownload';
import { mergeListRowAfterSave as mergeSavedRow } from './listPageRuntime';
import utils from "../utils";
import { evaluateRule as evaluateButtonVisibleRuleCore, readOnlyInteger, compareReadOnlyNumbers, readOnlyNumbers, readOnlyValues, decimalFormValue, readDecimalResponse } from "./buttonVisibleRule";
import {
	cropImageFile
} from "./imageUploadCropper";
import * as XLSX from 'xlsx'; //官网https://docs.sheetjs.com/docs/api/parse-options
import { relationArray, relationDisplayText, selectedRelationRows, refreshSelectedRelationRows, relationWriteEntity } from './relationReadValues';
import { spreadsheetDecimalCells, spreadsheetImportBody, spreadsheetJsonNumber, spreadsheetNumericText } from './spreadsheetDecimalImport';

import pageWriteSchema from './page-write-schema.generated.json';
import { captureOriginalDetailContext, confirmOriginalDetailAction, createPageWriteFilter, requestOriginalDetail, resetOriginalDetailRequests, submitOriginalDetailSave, validateOriginalDetail } from './pageWritePayload';

const filterPageWriteData = createPageWriteFilter(pageWriteSchema);
const originalDetailIdentity = () => JSON.stringify([uni.getStorageSync('loginStateId'), uni.getStorageSync('sysParams')]);

const TAB_BAR_PAGES = [
	"/pages/main/index",
	"/pages/main/menu",
	"/pages/main/my"
];
const CURRENT_PERMISSIONS_KEY = "currentPermissions";
const CURRENT_PERMISSIONS_VERSION_KEY = "currentPermissionsVersion";
const LEGACY_MEDIA_UPLOAD_PATH = '/admin/sys/upload/uploadImage';

// 请求共用加载框：仅记录接口路径和耗时，不保存请求参数、响应内容或登录信息。
const pendingRequests = new Map();
const requestLoadingEvents = [];
let requestSequence = 0;
let requestLoadingTimer = null;
let requestLoadingHideTimer = null;
let requestLoadingVisible = false;
let requestLoadingShownAt = 0;

// #ifdef H5
let requestLoadingElement = null;
// #endif

/** Web 沿用 uni-app 的原加载样式，公共请求独立持有遮罩节点。 */
function showRequestLoading(titleText = '加载中') {
	// #ifdef H5
	if (typeof document !== 'undefined' && document.body) {
		const overlay = document.createElement('uni-toast');
		overlay.setAttribute('data-metarill-request-loading', '');
		overlay.setAttribute('role', 'status');

		const mask = document.createElement('div');
		mask.className = 'uni-mask';
		mask.style.background = 'transparent';
		mask.addEventListener('touchmove', event => event.preventDefault(), { passive: false });

		const panel = document.createElement('div');
		panel.className = 'uni-toast';
		const spinner = document.createElement('i');
		spinner.className = 'uni-toast__icon uni-loading';
		const title = document.createElement('p');
		title.className = 'uni-toast__content';
		title.textContent = titleText;

		panel.append(spinner, title);
		overlay.append(mask, panel);
		document.body.append(overlay);
		requestLoadingElement = overlay;
		return;
	}
	// #endif
	uni.showLoading({ title: titleText, mask: true });
}

/** Web 直接释放自己的遮罩，避免原生提示的交错过渡留下阻塞节点。 */
function hideRequestLoading() {
	// #ifdef H5
	if (requestLoadingElement) {
		requestLoadingElement.remove();
		requestLoadingElement = null;
		return;
	}
	// #endif
	uni.hideLoading();
}

/** 记录有限的请求时序，便于排查偶发加载状态残留。 */
function recordRequestEvent(id, path, phase) {
	requestLoadingEvents.push({ id, path, phase, time: Date.now(), pending: pendingRequests.size });
	if (requestLoadingEvents.length > 80) {
		requestLoadingEvents.shift();
	}
}

/** 为每个请求取得独立凭据，只有最后一个请求结束时才关闭加载框。 */
function beginRequestLoading(path, showLoading, title) {
	const id = ++requestSequence;
	pendingRequests.set(id, { id, path, startedAt: Date.now(), showLoading });
	recordRequestEvent(id, path, 'start');
	if (showLoading) {
		clearTimeout(requestLoadingHideTimer);
		requestLoadingHideTimer = null;
		if (!requestLoadingVisible && requestLoadingTimer === null) {
			// 快速请求不显示；串联和并发请求共用同一个待显示任务。
			requestLoadingTimer = setTimeout(() => {
				requestLoadingTimer = null;
				requestLoadingVisible = true;
				requestLoadingShownAt = Date.now();
				showRequestLoading(title);
				recordRequestEvent(id, path, 'show');
			}, 150);
		}
	}
	return {
		id,
		/** 幂等释放，避免 success、complete、超时同时到达时重复扣减。 */
		finish(phase) {
			if (!pendingRequests.delete(id)) {
				return;
			}
			recordRequestEvent(id, path, phase);
			if (Array.from(pendingRequests.values()).some(item => item.showLoading)) {
				return;
			}
			clearTimeout(requestLoadingTimer);
			requestLoadingTimer = null;
			if (requestLoadingVisible && requestLoadingHideTimer === null) {
				// 保留最短显示时间，让串联的新请求取消待关闭任务。
				requestLoadingHideTimer = setTimeout(() => {
					requestLoadingHideTimer = null;
					requestLoadingVisible = false;
					hideRequestLoading();
					recordRequestEvent(id, path, 'hide');
				}, Math.max(0, 50 - (Date.now() - requestLoadingShownAt)));
			}
		}
	};
}

/** 裁切和顺序上传可能跨多次回调，完整批次只使用发起时的会话及项目。 */
function captureUploadContext(isCurrent) {
	const identity = () => JSON.stringify([uni.getStorageSync('loginStateId'), uni.getStorageSync('sysParams')]);
	const initial = identity();
	return () => (typeof isCurrent !== 'function' || isCurrent()) && identity() === initial;
}

var yzp = {
	/** 原详情常量与回显共用等值匹配，避免选项在二进制转换后重合。 */
	decimalFormValue(value) { return decimalFormValue(value); },
	readOnlyInteger(value) { return readOnlyInteger(value); },
	compareReadOnlyNumbers(operation, left, right) { return compareReadOnlyNumbers(operation, left, right); },
	get readOnlyNumbers() { return readOnlyNumbers; },
	get readOnlyValues() { return readOnlyValues; },
	// 保留原平台列表的保存通知入口，复用生成列表的字段合并规则。
	mergeListRowAfterSave(row, entity) { return mergeSavedRow(row, entity); },
	/** 原平台详情沿用原请求，回执只作用于当前记录和父级。 */
	requestOriginalDetail(page, options) {
		return requestOriginalDetail(page, options, { request: value => this.request(value), getIdentity: originalDetailIdentity });
	},
	captureOriginalDetailContext(page) { return captureOriginalDetailContext(page, originalDetailIdentity); },
	validateOriginalDetail(page, onValid, onError) { return validateOriginalDetail(page, onValid, onError, originalDetailIdentity); },
	resetOriginalDetailRequests(page) { resetOriginalDetailRequests(page); },
	confirmOriginalDetailAction(page, options) {
		return confirmOriginalDetailAction(page, options, {
			request: value => this.request(value),
			getIdentity: originalDetailIdentity,
			showModal: value => uni.showModal(value),
			hasPagePermission: (pageId, permission) => this.hasPagePermission(pageId, permission)
		});
	},
	saveOriginalDetail(page, options) {
		return submitOriginalDetailSave(page, options, {
			request: value => this.request(value),
			filterPageWriteData,
			getIdentity: originalDetailIdentity,
			showMessage: content => uni.showModal({ showCancel: false, content })
		});
	},
	/** 登录失效和主动退出复用同一清理入口，宿主可保留纯界面偏好。 */
	clearLoginStorage() {
		uni.clearStorageSync();
	},
	// 关系派生值与持久化载荷分离，所有生成页面复用相同数组与空值语义。
	relationArray,
	relationDisplayText,
	selectedRelationRows,
	refreshSelectedRelationRows,
	relationWriteEntity,
	normalizePageUrl(url) {
		if (utils.isBlank(url)) {
			return "";
		}
		var normalizedUrl = String(url).trim();
		if (normalizedUrl.indexOf("#") === 0) {
			normalizedUrl = normalizedUrl.substring(1);
		}
		if (normalizedUrl.indexOf("/") !== 0) {
			normalizedUrl = "/" + normalizedUrl;
		}
		return normalizedUrl;
	},
	buildQueryString(params) {
		if (!params || typeof params !== "object") {
			return "";
		}
		var queryItems = [];
		Object.keys(params).forEach((key) => {
			var value = params[key];
			if (value === undefined || value === null || value === "") {
				return;
			}
			queryItems.push(encodeURIComponent(key) + "=" + encodeURIComponent(String(value)));
		});
		return queryItems.length > 0 ? "?" + queryItems.join("&") : "";
	},
	isTabBarPage(url) {
		var normalizedUrl = this.normalizePageUrl(url);
		var routePath = normalizedUrl.split("?")[0];
		return TAB_BAR_PAGES.indexOf(routePath) >= 0;
	},
	getCurrentPageRedirectUrl() {
		var currentPages = typeof getCurrentPages === "function" ? getCurrentPages() : [];
		if (!currentPages || currentPages.length === 0) {
			return "";
		}
		var currentPage = currentPages[currentPages.length - 1] || {};
		var route = currentPage.route || currentPage.__route__ || "";
		if (utils.isBlank(route)) {
			return "";
		}
		var normalizedRoute = this.normalizePageUrl(route);
		if (normalizedRoute === "/pages/login") {
			return "";
		}
		var queryString = this.buildQueryString(currentPage.options || {});
		return normalizedRoute + queryString;
	},
	goLoginWithRedirect(redirectUrl) {
		var targetUrl = redirectUrl || this.getCurrentPageRedirectUrl();
		var loginUrl = "/pages/login";
		if (!utils.isBlank(targetUrl)) {
			loginUrl += "?redirect=" + encodeURIComponent(this.normalizePageUrl(targetUrl));
		}
		this.clearLoginStorage();
		// 登录失效先清除共享菜单，防止旧身份响应继续提交。
		uni.$emit("onLogout");
		uni.reLaunch({
			url: loginUrl
		});
	},
	navigateAfterLogin(redirectUrl) {
		var normalizedUrl = this.normalizePageUrl(redirectUrl);
		if (utils.isBlank(normalizedUrl) || normalizedUrl === "/pages/login") {
			uni.switchTab({
				url: "/pages/main/index"
			});
			return;
		}
		if (this.isTabBarPage(normalizedUrl)) {
			uni.switchTab({
				url: normalizedUrl
			});
			return;
		}
		uni.switchTab({
			url: "/pages/main/index",
			success: () => {
				setTimeout(() => {
					uni.navigateTo({
						url: normalizedUrl
					});
				}, 100);
			}
		});
	},
	importSuccessAction(res, that, isCurrent = () => true) {
		if (!isCurrent()) return;
		if (res.code == 200) {
			uni.showModal({
				showCancel: false,
				title: "导入成功",
				content: res.data,
				success(modal) {
					if (modal.confirm && isCurrent()) {
						that.refreshData();
					}
				}
			})
		} else {
			uni.showModal({
				showCancel: false,
				content: res.msg
			})
		}
	},
	chooseImportFile(onSelect, timeHeaders = [], decimalHeaders = [], integerHeaders = [], preserveAllNumbers = false, rejectDuplicateHeaders = false, isCurrent = () => true) {
		uni.chooseFile({
			count: 1, //默认100
			extension: ['.xls', '.xlsx', '.csv'],
			success: function (res) {
				if (!isCurrent()) return;
				const file = res.tempFiles[0];
				this.filePath = file.path
				this.fileName = file.name.split('.')[0]
				// 获取文件流
				const fileReader = new FileReader();
				fileReader.onload = ev => {
					if (!isCurrent()) return;
					try {
						const data = ev.target.result;
						const isCsv = /\.csv$/i.test(file.name);
						const numericHeaders = new Set([...decimalHeaders, ...integerHeaders]);
						const bookFiles = (preserveAllNumbers || numericHeaders.size > 0) && /\.xlsx$/i.test(file.name);
						const workbook = XLSX.read(data, { type: "binary", cellDates: true, ...(bookFiles ? { bookFiles } : {}) });
						const firstSheetName = workbook.SheetNames[0];
						const worksheet = workbook.Sheets[firstSheetName];
						const dateCells = Object.entries(worksheet ?? {}).filter(([, cell]) => cell?.t === 'd');
						// 读取首表原始数字以恢复日历毫秒，含 TIME 的生成页还需原始数值格式来区分时长和日期。
						const rawSheet = !isCsv && (dateCells.length > 0 || timeHeaders.length > 0)
							? XLSX.read(data, { type: "binary", cellDates: false, cellNF: timeHeaders.length > 0, sheets: 0 }).Sheets[firstSheetName]
							: undefined;

						if (dateCells.length > 0) {
							const dateOffset = workbook.Workbook?.WBProps?.date1904 ? 1462 : 0;
							for (const [address, cell] of dateCells) {
								if (isCsv) {
									// CSV 自带日期文本，保留微秒和夏令时缺口时刻。
									if (typeof cell.w === 'string') {
										cell.t = 's';
										cell.v = cell.w;
									}
									continue;
								}

								const raw = rawSheet?.[address];
								if (raw?.t !== 'n' || !Number.isFinite(raw.v)) continue;
								const serial = raw.v + dateOffset;
								// Excel 1900 日期系统有一个虚构的闰日，沿用库对这个序列的原处理。
								if (serial >= 60 && serial < 61) continue;
								const epoch = Date.UTC(1899, 11, serial < 60 ? 31 : 30);
								cell.v = new Date(epoch + Math.round(serial * 86_400_000));
							}
						}

						// 标准导入只处理已声明的字段。定制导入交给手写业务判别列含义，保留所有数值词元。
						const importColumns = new Map();
						const physicalHeaders = rejectDuplicateHeaders ? new Set() : null;
						const rowOptions = { UTC: true };
						if ((physicalHeaders || preserveAllNumbers || rawSheet && timeHeaders.length > 0 || numericHeaders.size > 0) && worksheet?.['!ref']) {
							const { s: first, e: last } = XLSX.utils.decode_range(worksheet['!ref']);
							const used = new Set();
							for (let column = first.c; column <= last.c; column++) {
								const headerCell = worksheet[XLSX.utils.encode_cell({ r: first.r, c: column })];
								const base = headerCell ? XLSX.utils.format_cell(headerCell, null, rowOptions) : '__EMPTY';
								// SheetJS 会重命名同名列，也会省略空数据格。标准导入在转换前按原表头拒绝重复。
								if (physicalHeaders && headerCell && base !== '') {
									if (physicalHeaders.has(base)) {
										uni.showModal({ showCancel: false, content: '导入标题重复，请核对模板。' });
										return;
									}
									physicalHeaders.add(base);
								}
								let header = base;
								for (let suffix = 1; used.has(header); suffix++) header = base + '_' + suffix;
								used.add(header);
								if (preserveAllNumbers || timeHeaders.includes(header) || numericHeaders.has(header)) importColumns.set(header, column);
							}
						}
						const numericColumns = new Set();
						for (const [header, index] of importColumns) {
							if (preserveAllNumbers || numericHeaders.has(header)) numericColumns.add(index);
						}
						const numberAt = numericColumns.size > 0 ? spreadsheetDecimalCells(XLSX, workbook, data, isCsv, numericColumns) : null;
						const exactNumbers = new Map();

						// Excel 日期是无时区的本地日历值，移除时区标记后再交给原导入协议。
						const rows = XLSX.utils.sheet_to_json(worksheet, rowOptions);
						for (const row of rows) {
							for (const [column, value] of Object.entries(row)) {
								const columnIndex = importColumns.get(column);
								const address = columnIndex === undefined ? null : XLSX.utils.encode_cell({ r: row.__rowNum__, c: columnIndex });
								if (address && numberAt && numericColumns.has(columnIndex) && typeof value === 'number') {
									const exact = spreadsheetNumericText(numberAt(address), isCsv);
									if (exact) {
										const restored = preserveAllNumbers ? exact : decimalFormValue(exact);
										if (preserveAllNumbers || (integerHeaders.includes(column) && typeof restored === 'string')) {
											// 只替换序列化词元，保留原 JSON 数字类型与文本单元格。
											if (!exactNumbers.has(row)) exactNumbers.set(row, new Map());
											exactNumbers.get(row).set(column, spreadsheetJsonNumber(restored));
										} else row[column] = restored;
										continue;
									}
								}
								const raw = address && timeHeaders.includes(column) ? rawSheet?.[address] : undefined;
								// 忽略格式中的常量、颜色、条件和区域标记，保留经过时间标记 [h]、[m]、[s]。
								const tokens = raw?.z?.replace(/"[^"]*"|\\.|[_*].|\[(?![hms]+\])[^\]]*\]/gi, '').replace(/AM\/PM|A\/P/gi, '');
								if (raw?.t === 'n' && tokens && !/[dyeg]/i.test(tokens) && /[hs]|\[m+\]/i.test(tokens)) {
									const micros = Math.round(Math.abs(raw.v) * 86_400_000_000);
									if (!Number.isSafeInteger(micros)) {
										// 用原数值交给已存在的字段校验，避免超范围时被 Date 折回日内。
										row[column] = raw.v;
										continue;
									}
									const seconds = Math.floor(micros / 1_000_000);
									const hours = String(Math.floor(seconds / 3600)).padStart(2, '0');
									const minutes = String(Math.floor(seconds / 60) % 60).padStart(2, '0');
									const remainder = String(seconds % 60).padStart(2, '0');
									const fraction = String(micros % 1_000_000).padStart(6, '0').replace(/0+$/, '');
									row[column] = (raw.v < 0 && micros > 0 ? '-' : '') + hours + ':' + minutes + ':' + remainder + (fraction ? '.' + fraction : '');
								} else if (Object.prototype.toString.call(value) === '[object Date]') {
									row[column] = value.toISOString().slice(0, -1);
								}
							}
						}
						onSelect(rows, exactNumbers.size > 0 ? parentId => spreadsheetImportBody(rows, exactNumbers, parentId) : undefined)
					} catch (e) {
						console.error("上传失败", e)
					}
				}
				const blob = new Blob([file]);
				fileReader.readAsBinaryString(blob);
			}
		});
	},
	back: function () {
		var currentPages = getCurrentPages();
		if (currentPages.length == 1) {
			uni.reLaunch({
				url: "/pages/main/index"
			})
		} else {
			uni.navigateBack();
		}
	},
	showDetailPageSuccessToast: function (action) {
		var title = '保存成功';
		if (action == 'delete') {
			title = '删除成功';
		} else if (action == 'copy') {
			title = '复制成功';
		}
		//延迟100毫秒显示，否则会随着详情页被关掉
		setTimeout(function () {
			uni.showToast({
				title: title,
				icon: 'success'
			})
		}, 100);
	},
	requestSuccessHandler: function (res) {
		if (res.code == 200) {
			this.showSuccessToast();
		} else {
			this.showErrorModal(res.msg);
		}
	},
	showSuccessToast: function () {
		uni.showToast({
			title: '执行成功',
			icon: 'success'
		})
	},
	showErrorModal: function (msg) {
		uni.showModal({
			title: "错误提示",
			showCancel: false,
			content: msg
		})
	},
	/** 回执和延后执行的界面动作都属于原发起页面。 */
	customButtonHandler: function (res, that, isAutoCloseAfterAction, type, isCurrent = () => true, recordId = that?.id) {
		if (!isCurrent()) return;
		if (res.code == 200) {
			if (res.data && res.data.type === 'metarillGenerate') {
				// 生成包只从当前 API 认证下载，下载完成前不显示生成成功。
				const context = () => JSON.stringify([uni.getStorageSync('loginStateId'), uni.getStorageSync('sysParams')]);
				const original = context();
				const current = () => isCurrent() && context() === original;
				try {
					const request = generationDownloadRequest(res.data, getApp().globalData.environment.base_url, uni.getStorageSync('loginStateId'), uni.getStorageSync('sysParams'));
					downloadGeneration(request, current).then(() => {
						if (current()) uni.showToast({ title: '生成包已开始下载', icon: 'none' });
					}).catch(error => { if (current()) this.showErrorModal(error.message); });
				} catch (error) { if (current()) this.showErrorModal(error.message); }
				return;
			} else if (res.data && res.data.type && res.data.type == "path") {
				if (res.data.path.indexOf("?") >= 0) {
					uni.navigateTo({
						url: res.data.path
					})
				} else {
					uni.navigateTo({
						// 行内按钮采用点击记录的标识，详情和其他入口沿用当前页面标识。
						url: res.data.path + "?id=" + encodeURIComponent(recordId)
					})
				}
			} else if (res.data && res.data.type && res.data.type == "url") {
				utils.openUrl(res.data.url);
			} else {
				// 配置动作回执只触发原刷新流程，不能覆盖正在编辑的实体。
				var isConfigurationReceipt = res.data && res.data.type === 'metarillRefresh';
				if (isConfigurationReceipt && res.data.configuration && res.data.configuration.action === 'createMenu') {
					uni.$emit('onMenuConfigurationChanged', { projectId: res.data.projectId, adminTypeId: res.data.configuration.adminTypeId });
					if (!isCurrent()) return;
				}
				if (type && type == "list") {
					that.getList();
				} else {
					var isFunctionTableDetail = that && that.page_is_function_table;
					// 详情页按钮默认不关闭，刷新当前详情页和子表；配置“执行后自动关闭”时才关闭当前页
					if (isAutoCloseAfterAction) {
						if (typeof that.emitDetailChange === 'function') {
							that.emitDetailChange('save');
						}
						if (typeof that.closeDetail === 'function') {
							that.closeDetail();
						} else {
							uni.navigateBack();
						}
					} else if (isFunctionTableDetail) {
						// 功能表没有物理实体，按钮成功后不能调用标准详情刷新。
					} else {
						if (typeof that.getEntity === 'function') {
							that.getEntity();
						}
						if (typeof that.refreshSonsData === 'function') {
							that.refreshSonsData();
						}
					}

					var dataType = Object.prototype.toString.call(res.data);
					if (dataType == "[object Object]" && !isConfigurationReceipt) {
						that.entity = res.data;
					}
				}

				setTimeout(() => {
					if (isCurrent()) this.showSuccessToast();
				}, 500);
			}
		} else {
			setTimeout(() => {
				if (isCurrent()) uni.hideToast();
			}, 500);
			this.showErrorModal(res.msg);
		}
	},
	evaluateButtonVisibleRule(ruleJson, entity) {
		return evaluateButtonVisibleRuleCore(ruleJson, entity || {});
	},
	evaluateColumnVisibleRule(ruleJson, entity) {
		return evaluateButtonVisibleRuleCore(ruleJson, entity || {});
	},
	normalizeCurrentPermissions(permissions) {
		// 统一权限快照结构，缺失字段一律按空权限处理。
		const currentPermissions = permissions || {};
		return {
			isSuper: currentPermissions.isSuper === true,
			pagePermissions: currentPermissions.pagePermissions || {},
			buttonPermissions: Array.isArray(currentPermissions.buttonPermissions) ? currentPermissions.buttonPermissions : []
		};
	},
	saveCurrentPermissions(permissions) {
		// 权限快照只用于前端按钮隐藏，真实权限仍以后端拦截器为准。
		const normalizedPermissions = this.normalizeCurrentPermissions(permissions);
		uni.setStorageSync(CURRENT_PERMISSIONS_KEY, normalizedPermissions);
		const nextVersion = Number(uni.getStorageSync(CURRENT_PERMISSIONS_VERSION_KEY) || 0) + 1;
		uni.setStorageSync(CURRENT_PERMISSIONS_VERSION_KEY, nextVersion);
		return normalizedPermissions;
	},
	getCurrentPermissions() {
		return this.normalizeCurrentPermissions(uni.getStorageSync(CURRENT_PERMISSIONS_KEY));
	},
	refreshCurrentPermissions(success, fail, { isCurrent, showLoading, showError, timeout, complete } = {}) {
		// 刷新失败时清空快照，详情可用当前轮次保护权限快照和页面状态。
		var that = this;
		// 页面自身也会刷新权限；账号或项目已切换时不得覆盖新菜单提交的权限快照。
		const readContext = () => JSON.stringify([uni.getStorageSync('loginStateId'), uni.getStorageSync('userInfo'), uni.getStorageSync('sysParams')]);
		const context = readContext();
		return this.request({
			url: '/admin/sys/yz_manager/getCurrentPermissions',
			sendSessionId: true,
			showLoading,
			showError,
			timeout,
			complete,
			isCurrent: () => context === readContext() && (typeof isCurrent !== 'function' || isCurrent()),
			success: function(res) {
				if (res.code == 200) {
					const permissions = that.saveCurrentPermissions(res.data);
					if (success) {
						success(permissions);
					}
					return;
				}
				that.saveCurrentPermissions(null);
				if (fail) {
					fail(res);
				}
			},
			fail: function(res) {
				that.saveCurrentPermissions(null);
				if (fail) {
					fail(res);
				}
			}
		});
	},
	hasPagePermission(pageId, permissionValue) {
		// 标准页面权限允许 is_all 覆盖新增、修改、删除、查询和导出。
		const permissions = this.getCurrentPermissions();
		if (permissions.isSuper) {
			return true;
		}
		if (utils.isBlank(pageId) || utils.isBlank(permissionValue)) {
			return false;
		}
		const pagePermissions = permissions.pagePermissions || {};
		const values = pagePermissions[String(pageId)] || [];
		if (!Array.isArray(values)) {
			return false;
		}
		if (permissionValue === 'is_all') {
			return values.indexOf('is_all') >= 0;
		}
		return values.indexOf('is_all') >= 0 || values.indexOf(permissionValue) >= 0;
	},
	hasButtonPermission(buttonId) {
		// 自定义按钮只认具体 config_button.id，普通角色的 is_all 不自动覆盖。
		const permissions = this.getCurrentPermissions();
		if (permissions.isSuper) {
			return true;
		}
		if (utils.isBlank(buttonId)) {
			return false;
		}
		return (permissions.buttonPermissions || []).indexOf(String(buttonId)) >= 0;
	},
	isButtonVisible(config, entity, readOnlyCondition) {
		const currentConfig = config || {};
		// 先校验按钮授权，再执行原有显示方案和动态显示规则。
		if (!utils.isBlank(currentConfig.buttonId) && !this.hasButtonPermission(currentConfig.buttonId)) {
			return false;
		}
		const visibleScheme = currentConfig.visibleScheme || 'Normal';
		if (visibleScheme === 'Hidden') {
			return false;
		}
		if (visibleScheme === 'OnlyDeve') {
			return false;
		}
		if (visibleScheme === 'VisibleWhenWritable' && readOnlyCondition) {
			return false;
		}
		if (visibleScheme === 'Normal') {
			if (readOnlyCondition || utils.isBlank(entity && entity.id)) {
				return false;
			}
		}
		return evaluateButtonVisibleRuleCore(currentConfig.visibleRuleJson, entity || {}, currentConfig.jsonObjectFields,
			currentConfig.booleanOptionFields, currentConfig.fieldAliases, currentConfig.calendarFields, undefined, currentConfig.timeFields);
	},
	isColumnVisible(config, entity) {
		const currentConfig = config || {};
		return evaluateButtonVisibleRuleCore(currentConfig.visibleCondition, entity || {}, currentConfig.jsonObjectFields,
			currentConfig.booleanOptionFields, currentConfig.fieldAliases, currentConfig.calendarFields, currentConfig.constantDisplayFields, currentConfig.timeFields);
	},
	showUploadSuccess: function (hideLoading = true) {
		if (hideLoading) uni.hideLoading();
		uni.showToast({
			title: "上传成功",
			icon: "success"
		})
	},
	showUploadToast: function () {
		uni.showLoading({
			title: "上传中",
			mask: true
		});
	},
	// 把uni-file-picker组件的数据格式转换为数据库存储时的格式
	imgComponentToDBFormat: function (imgAry) {
		var result = [];
		for (let i = 0; i < imgAry.length; i++) {
			var obj = {};
			obj.n = imgAry[i].name;
			obj.e = imgAry[i].extname;
			obj.p = imgAry[i].relative_path;
			result.push(obj);
		}
		return result;
	},
	/**
	 * 兼容 uni-file-picker、H5 原生 File 和历史字符串路径，统一转成上传对象。
	 */
	normalizeUploadFileInput: function (fileOrPath) {
		if (typeof fileOrPath === "string") {
			return {
				path: fileOrPath,
				name: fileOrPath.substring(fileOrPath.lastIndexOf("/") + 1),
				size: 0,
				mimeType: ""
			};
		}
		var file = fileOrPath || {};
		var rawFile = file.rawFile || file.file || null;
		var path = file.path || file.tempFilePath || file.tempFile || "";
		var objectUrl = "";
		if (!path && rawFile && typeof URL !== "undefined" && typeof URL.createObjectURL === "function") {
			objectUrl = URL.createObjectURL(rawFile);
			path = objectUrl;
		}
		return {
			path: path,
			name: file.name || (rawFile && rawFile.name) || path.substring(path.lastIndexOf("/") + 1) || "未命名文件",
			size: file.size || (rawFile && rawFile.size) || 0,
			mimeType: file.mimeType || file.type || (rawFile && rawFile.type) || "",
			rawFile: rawFile,
			nativeObjectUrl: file.nativeObjectUrl || objectUrl,
			isCroppedUploadFile: file.isCroppedUploadFile === true,
			shouldRevokeUploadObjectUrl: file.shouldRevokeUploadObjectUrl === true || !!objectUrl
		};
	},
	/**
	 * 把 uni-file-picker 的 select 事件整理为顺序上传需要的文件对象。
	 */
	normalizeSelectedUploadFiles: function (e) {
		if (e && Array.isArray(e.tempFiles) && e.tempFiles.length) {
			return e.tempFiles.map((file) => this.normalizeUploadFileInput(file));
		}
		return ((e && e.tempFilePaths) || []).map((path) => this.normalizeUploadFileInput(path));
	},
	/**
	 * 回收裁切过程生成的临时对象 URL，避免 H5 多图上传后占用内存。
	 */
	revokeCroppedUploadFile: function (fileOrFiles) {
		if (typeof URL === 'undefined' || typeof URL.revokeObjectURL !== 'function') return;
		const files = Array.isArray(fileOrFiles) ? fileOrFiles : [fileOrFiles];
		const owned = files.filter(file => file?.nativeObjectUrl && (file.isCroppedUploadFile || file.shouldRevokeUploadObjectUrl));
		for (const url of new Set(owned.map(file => file.nativeObjectUrl))) URL.revokeObjectURL(url);
	},
	/**
	 * 标准图片/附件控件的批量上传入口：默认原图直传，显式开启时才逐个裁切。
	 */
	uploadSelectedFiles: async function (e, options, onComplete) {
		if (typeof options === "function") {
			onComplete = options;
			options = {};
		}
		var uploadOptions = options || {};
		const current = captureUploadContext(uploadOptions.isCurrent);
		if (!current()) return [];
		var selectedFiles = this.normalizeSelectedUploadFiles(e);
		if (!selectedFiles.length) {
			return [];
		}
		var preparedFiles = [];
		var uploadedResults = [];
		let loading;
		try {
			for (let i = 0; i < selectedFiles.length; i++) {
				var preparedFile = uploadOptions.cropImages === true ? await cropImageFile(selectedFiles[i], uploadOptions) : selectedFiles[i];
				if (preparedFile) {
					preparedFiles.push(preparedFile);
				}
				if (!current()) return [];
			}
			if (!preparedFiles.length) {
				return [];
			}
			loading = beginRequestLoading(LEGACY_MEDIA_UPLOAD_PATH, true, '上传中');
			for (let i = 0; i < preparedFiles.length; i++) {
				var res = await this.uploadFile(preparedFiles[i], null, Object.assign({}, uploadOptions, {
					cropImages: false,
					showLoading: false,
					isCurrent: current,
					releaseObjectUrls: false,
					throwOnError: true
				}));
				if (!current()) return [];
				if (res && res.data) {
					uploadedResults.push(res.data);
				}
			}
			loading.finish('success');
			if (uploadedResults.length) this.showUploadSuccess(false);
			if (onComplete && current()) {
				onComplete(uploadedResults);
			}
			return uploadedResults;
		} catch (e) {
			if (current()) {
				loading?.finish('fail');
				uni.showModal({
					title: "上传失败",
					content: e.message || "上传失败",
					showCancel: false
				});
			}
			return [];
		} finally {
			loading?.finish('stale');
			this.revokeCroppedUploadFile([...selectedFiles, ...preparedFiles]);
		}
	},
	uploadFile: async function (fileOrPath, success, options) {
		const uploadOptions = options || {};
		const current = captureUploadContext(uploadOptions.isCurrent);
		if (!current()) return null;
		const uploadFile = this.normalizeUploadFileInput(fileOrPath);
		let preparedFile = uploadFile;
		let loading;
		try {
			try {
				if (uploadOptions.cropImages === true) preparedFile = await cropImageFile(uploadFile, uploadOptions);
			} catch (error) {
				if (!current()) return null;
				if (uploadOptions.throwOnError) throw error;
				uni.showModal({ title: "裁切失败", content: error.message || "图片裁切失败", showCancel: false });
				return null;
			}
			if (!preparedFile || !current()) return null;

			const loginStateId = uni.getStorageSync('loginStateId');
			if (!loginStateId) {
				this.relogin(this.getCurrentPageRedirectUrl());
				return null;
			}
			const header = { loginStateId };
			const sysParams = uni.getStorageSync('sysParams');
			if (sysParams) header.sysParams = encodeURIComponent(JSON.stringify(sysParams));
			if (uploadOptions.showLoading !== false) loading = beginRequestLoading(LEGACY_MEDIA_UPLOAD_PATH, true);

			return await new Promise((resolve, reject) => {
				let settled = false;
				const finish = (settle, value) => {
					if (settled) return;
					settled = true;
					settle(value);
				};
				const requestOptions = {
					url: getApp().globalData.environment.base_url + LEGACY_MEDIA_UPLOAD_PATH,
					name: 'file',
					header,
					formData: { modelName: '', column: '', file: preparedFile.path },
					success(response) {
						if (settled) return;
						if (!current()) {
							finish(resolve, null);
							return;
						}
						try {
							const data = typeof response.data === 'string' ? JSON.parse(response.data) : response.data;
							if (data.code != 200) throw new Error(data.msg || "上传失败");
							if (success) success(data);
							finish(resolve, data);
						} catch (error) {
							if (uploadOptions.throwOnError) {
								finish(reject, error);
								return;
							}
							uni.showModal({ title: "上传失败", content: error.message || "上传失败", showCancel: false });
							finish(resolve, null);
						}
					},
					fail(response) {
						if (settled) return;
						if (!current()) {
							finish(resolve, null);
							return;
						}
						const error = new Error(response?.errMsg || "上传失败");
						if (uploadOptions.throwOnError) {
							finish(reject, error);
							return;
						}
						uni.showToast({ icon: "error", title: "上传失败" });
						finish(resolve, null);
					},
					complete() { finish(resolve, null); }
				};
				// 原生 H5 文件走 file，其他客户端沿用 filePath。
				if (preparedFile.rawFile && (preparedFile.nativeObjectUrl || (typeof File !== 'undefined' && preparedFile.rawFile instanceof File))) {
					requestOptions.file = preparedFile.rawFile;
				}
				if (preparedFile.path) requestOptions.filePath = preparedFile.path;
				uni.uploadFile(requestOptions);
			});
		} finally {
			loading?.finish(current() ? 'complete' : 'stale');
			if (uploadOptions.releaseObjectUrls !== false) this.revokeCroppedUploadFile([uploadFile, preparedFile]);
		}
	},
	exitLogin: function () {
		var that = this;
		uni.showModal({
			content: "您确认要退出登录吗？",
			success: function (res) {
				if (res.confirm) {
					that.clearLoginStorage();
					// 主动登出也先清除共享菜单，防止旧身份响应继续提交。
					uni.$emit("onLogout");
					// uni.removeStorageSync("sessionId");
					// uni.removeStorageSync("loginStateId");
					// uni.removeStorageSync("user_info");
					uni.reLaunch({
						url: "/pages/login"
					})
				}
			}
		})
	},
	checkLogin() {
		if (uni.getStorageSync("loginStateId")) {
			return true;
		} else {
			return false;
		}
	},
	relogin(redirectUrl) {
		uni.showModal({
			showCancel: false,
			content: "尚未登录或已过期，请重新登录",
			success: () => {
				this.goLoginWithRedirect(redirectUrl);
			}
		})
	},
	/** 返回加载框诊断快照，调用方无法修改内部请求状态。 */
	getRequestLoadingState() {
		return {
			visible: requestLoadingVisible,
			pending: Array.from(pendingRequests.values()).map(item => ({
				...item, elapsed: Date.now() - item.startedAt
			})),
			events: requestLoadingEvents.map(item => ({ ...item }))
		};
	},
	/** 统一请求入口：保留原有业务回调，并保证每个请求只收尾一次。 */
	request(obj) {
		const url = getApp().globalData.environment.base_url + obj.url;
		const path = String(obj.url).split(/[?#]/)[0];
		const decimalResponse = obj.decimalResponse || (obj.decimalResponseFields && { fields: obj.decimalResponseFields });
		const header = Object.assign({}, obj.header || {});
		const timeout = Number.isFinite(Number(obj.timeout)) && Number(obj.timeout) > 0 ? Number(obj.timeout) : 60000;
		if (uni.getStorageSync("sysParams")) {
			header.sysParams = encodeURIComponent(JSON.stringify(uni.getStorageSync("sysParams")));
		}
		if (obj.sendSessionId) {
			if (uni.getStorageSync("loginStateId")) {
				header.loginStateId = uni.getStorageSync("loginStateId");
			} else if (!obj.sendSessionIdFalseNotReturn) {
				this.relogin(this.getCurrentPageRedirectUrl());
				return;
			}
		}

		const loading = beginRequestLoading(path, obj.showLoading !== false);
		let settled = false;
		let requestTask;
		let watchdog;
		/** 隔离业务回调异常，确保 complete 和加载凭据释放仍会执行。 */
		const callCallback = (callback, value) => {
			if (typeof callback !== 'function') return;
			try {
				callback.call(obj, value);
			} catch (error) {
				recordRequestEvent(loading.id, path, 'callback-error');
				console.error('[YZP请求] 回调执行失败：' + path, error);
			}
		};
		/** 可选的时效守卫在全局提示之前执行；未接入的旧调用保持原有行为。 */
		const isCurrent = () => {
			if (typeof obj.isCurrent !== 'function') return true;
			try {
				return obj.isCurrent.call(obj) !== false;
			} catch (error) {
				// 守卫无法确定时效时不提交副作用，但仍完成请求的资源释放。
				recordRequestEvent(loading.id, path, 'guard-error');
				console.error('[YZP请求] 时效检查失败：' + path, error);
				return false;
			}
		};
		/** 成功、失败、同步异常和超时统一收尾，忽略取消后的迟到响应。 */
		const settle = (phase, res = {}) => {
			if (settled) return;
			res = res || {};
			settled = true;
			clearTimeout(watchdog);
			let data = res.data;
			try {
				if (!isCurrent()) {
					recordRequestEvent(loading.id, path, 'stale');
					return;
				}
				if (phase === 'success') {
					// 已发布的精确数值请求读取 JSON 原文，避免 SDK 在回调前舍入小数。
					if (decimalResponse && typeof data === 'string') {
						try { data = readDecimalResponse(data, decimalResponse); }
						catch { data = null; }
					}
					if (data == null) {
						if (obj.showError !== false) uni.showModal({ title: '请求失败', content: '接口返回内容为空', showCancel: false });
					} else if (data.status == 500) {
						if (obj.showError !== false) uni.showModal({ title: '请求失败', content: data.message || '服务器处理失败', showCancel: false });
					} else if ((data.code == 500 || data.code == 401) && data.msg === '登录超时') {
						this.relogin(this.getCurrentPageRedirectUrl());
					} else {
						callCallback(obj.success, data);
					}
				} else {
					// 网络错误通常只有 errMsg，不能再取 res.data 丢掉错误信息。
					if (typeof obj.fail === 'function') {
						callCallback(obj.fail, res);
					} else {
						const message = /timeout/.test(res.errMsg || '') ? '请求超时，请稍后重试' : '网络请求失败，请稍后重试';
						if (obj.showError !== false) uni.showModal({ title: '请求失败', content: message, showCancel: false });
					}
				}
			} finally {
				// 旧响应也释放凭据并通知 complete；调用方自行按请求序号决定是否收尾界面。
				// 先运行业务回调，再释放凭据，串联的新请求会继续持有加载框。
				loading.finish(phase);
				callCallback(obj.complete, data === undefined ? res : data);
			}
		};
		/** 先主动收尾再调用 SDK，取消无回调的平台也不会留下加载凭据或超时任务。 */
		const abortRequest = () => {
			if (settled) return;
			settle('abort', { errMsg: 'request:fail abort' });
			if (requestTask && typeof requestTask.abort === 'function') {
				return requestTask.abort();
			}
		};

		// SDK 超时之外再做兜底，防止异常平台路径没有触发任何完成回调。
		watchdog = setTimeout(() => {
			try {
				settle('timeout', { errMsg: 'request:fail timeout' });
			} finally {
				if (requestTask && typeof requestTask.abort === 'function') {
					requestTask.abort();
				}
			}
		}, timeout + 1000);
		try {
			requestTask = uni.request({
				url,
				// 生成清单裁剪标准写入 DTO；客户端适配不替代服务端白名单与权限校验。
				data: filterPageWriteData(path, obj.method || 'GET', utils.isBlank(obj.data) ? {} : obj.data),
				dataType: decimalResponse ? 'text' : obj.dataType || 'json',
				header,
				method: obj.method || 'GET',
				timeout,
				success: res => settle('success', res),
				fail: res => settle('fail', res),
				complete: res => {
					// 常规路径已收尾；仍兼容平台仅触发 complete 的异常路径。
					if (!settled) settle('fail', res);
				}
			});
			// 包装保留任务成员的读取与调用，原生方法仍以原任务为 this，避免破坏 SDK 内部状态。
			return new Proxy({}, {
				get(target, key) {
					if (key === 'abort') return abortRequest;
					const value = requestTask && requestTask[key];
					return typeof value === 'function' ? value.bind(requestTask) : value;
				},
				set(target, key, value) {
					if (!requestTask) return false;
					requestTask[key] = value;
					return true;
				}
			});
		} catch (error) {
			settle('start-error', { errMsg: 'request:fail ' + (error.message || String(error)) });
		}
	}
};

export default yzp;
