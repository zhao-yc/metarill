<template>
	<view class="control-detail-editor">
		<view v-if="isCascadeTree" class="cascade-editor">
			<view class="editor-header">
				<view>
					<text class="editor-title">级连选择配置</text>
					<text class="editor-desc">通过表单维护数据源、层级和筛选规则，保存时会自动写回控件明细 JSON。</text>
				</view>
				<button v-if="isCrossTableMode" size="mini" type="primary" @click="addLevel">新增层级</button>
			</view>

			<view class="editor-row">
				<text class="editor-label">数据源模式</text>
				<radio-group class="source-mode-radio-group" @change="onSourceModeChange">
					<label
						v-for="item in sourceModeOptions"
						:key="item.value"
						class="source-mode-radio-item"
					>
						<radio
							:value="item.value"
							:checked="cascadeForm.sourceMode === item.value"
							color="#007aff"
						/>
						<text class="source-mode-radio-text">{{ item.text }}</text>
					</label>
				</radio-group>
			</view>

			<view class="editor-row">
				<text class="editor-label">显示分隔符</text>
				<uni-easyinput
					primaryColor="#007aff"
					v-model="cascadeForm.displayJoiner"
					maxlength="10"
					placeholder="默认 /"
				/>
			</view>

			<template v-if="isCrossTableMode">
				<view v-if="!cascadeForm.levels.length" class="editor-empty">
					<text>当前还没有层级，请先新增至少 2 级。</text>
				</view>

				<view v-for="(level, index) in cascadeForm.levels" :key="level.uid" class="level-card">
					<view class="level-card-header">
						<text class="level-card-title">第 {{ index + 1 }} 级</text>
						<view class="level-card-actions">
							<button size="mini" @click="moveLevel(index, -1)" :disabled="index === 0">上移</button>
							<button size="mini" @click="moveLevel(index, 1)" :disabled="index === cascadeForm.levels.length - 1">下移</button>
							<button size="mini" type="warn" @click="removeLevel(index)">删除</button>
						</view>
					</view>

					<view class="level-grid">
						<view class="editor-row">
							<text class="editor-label">显示名称</text>
							<uni-easyinput primaryColor="#007aff" v-model="level.label" placeholder="例如 省" />
						</view>

						<view class="editor-row">
							<text class="editor-label">数据表</text>
							<uni-easyinput primaryColor="#007aff" v-model="level.table" placeholder="例如 province" />
						</view>

						<view class="editor-row">
							<text class="editor-label">ID 字段</text>
							<uni-easyinput primaryColor="#007aff" v-model="level.idField" placeholder="默认 id" />
						</view>

						<view class="editor-row">
							<text class="editor-label">名称字段</text>
							<uni-easyinput primaryColor="#007aff" v-model="level.nameField" placeholder="默认 name" />
						</view>

						<view class="editor-row">
							<text class="editor-label">父级字段</text>
							<uni-easyinput
								primaryColor="#007aff"
								v-model="level.parentField"
								:disabled="index === 0"
								:placeholder="index === 0 ? '首级不用填写' : '例如 province_id'"
							/>
						</view>

						<view class="editor-row">
							<text class="editor-label">排序</text>
							<uni-easyinput primaryColor="#007aff" v-model="level.orderBy" placeholder="例如 sort_no asc,id asc" />
						</view>
					</view>
				</view>
			</template>

			<template v-else>
				<view class="level-card">
					<view class="level-card-header">
						<text class="level-card-title">同表递归配置</text>
					</view>

					<view class="level-grid">
						<view class="editor-row">
							<text class="editor-label">显示名称</text>
							<text class="editor-static-text">默认使用当前字段标题{{ resolvedFieldTitle ? `：${resolvedFieldTitle}` : '' }}</text>
						</view>

						<view class="editor-row">
							<text class="editor-label">数据表</text>
							<uni-easyinput primaryColor="#007aff" v-model="cascadeForm.selfTree.table" placeholder="例如 yz_role" />
						</view>

						<view class="editor-row">
							<text class="editor-label">ID 字段</text>
							<uni-easyinput primaryColor="#007aff" v-model="cascadeForm.selfTree.idField" placeholder="默认 id" />
						</view>

						<view class="editor-row">
							<text class="editor-label">名称字段</text>
							<uni-easyinput primaryColor="#007aff" v-model="cascadeForm.selfTree.nameField" placeholder="默认 name" />
						</view>

						<view class="editor-row">
							<text class="editor-label">父级字段</text>
							<uni-easyinput primaryColor="#007aff" v-model="cascadeForm.selfTree.parentField" placeholder="例如 parent_yz_role_id" />
						</view>

						<view class="editor-row">
							<text class="editor-label">排序</text>
							<uni-easyinput primaryColor="#007aff" v-model="cascadeForm.selfTree.orderBy" placeholder="例如 sort_no asc,id asc" />
						</view>

						<view class="editor-row">
							<text class="editor-label">根节点规则</text>
							<uni-data-select v-model="cascadeForm.selfTree.rootMode" :localdata="rootModeOptions" />
						</view>

						<view class="editor-row">
							<text class="editor-label">筛选命中方式</text>
							<uni-data-select v-model="cascadeForm.selfTree.filterMatchMode" :localdata="filterMatchModeOptions" />
						</view>
					</view>
				</view>
			</template>

			<view class="editor-preview">
				<text class="editor-label">生成的 JSON</text>
				<text selectable class="editor-preview-text">{{ serializedControlDetail }}</text>
			</view>
		</view>

		<view v-else-if="isListControl" class="plain-editor">
			<view class="editor-header">
				<view>
					<text class="editor-title">下拉列表配置</text>
					<text class="editor-desc">使用 JSON 维护目标数据表、显示字段、筛选条件和排序，目标数据表仅显示当前项目。</text>
				</view>
			</view>

			<view class="level-card">
				<view class="level-grid">
					<view class="editor-row">
						<text class="editor-label">目标数据表</text>
						<zxz-uni-data-select
							v-model="listForm.tableId"
							:localdata="configTableOptions"
							filterable
							dataKey="name"
							dataValue="id"
							@change="onListTableChange"
						/>
						<text v-if="listForm.table && !listForm.tableId" class="editor-tip-inline">当前表名：{{ listForm.table }}</text>
					</view>

					<view class="editor-row">
						<text class="editor-label">显示字段</text>
						<zxz-uni-data-select
							v-if="useListDisplayFieldPicker"
							v-model="listForm.nameField"
							:localdata="listDisplayFieldOptions"
							:clear="false"
							filterable
							placeholder="请选择显示字段"
						/>
						<uni-easyinput
							v-else
							primaryColor="#007aff"
							v-model="listForm.nameField"
							maxlength="50"
							placeholder="默认 name"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">筛选条件</text>
						<uni-easyinput
							primaryColor="#007aff"
							v-model="listForm.whereSql"
							maxlength="200"
							placeholder="例如 yz_project_id=@current_yz_project_id"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">排序</text>
						<uni-easyinput
							primaryColor="#007aff"
							v-model="listForm.orderBy"
							maxlength="100"
							placeholder="例如 sort_no asc,id desc"
						/>
					</view>
					<view v-if="listOptionFieldsSupported" class="editor-row">
						<text class="editor-label">辅助展示字段</text>
						<zxz-uni-data-select
							v-model="listForm.optionDetailField"
							:localdata="listOptionFields"
							filterable
							placeholder="可选，仅在下拉展开时显示"
							@change="onListOptionDetailChange"
						/>
						<text v-if="resolvedConfigColumnId && !listForm.optionDetailOverride && listForm.optionDetailField"
							class="editor-tip-inline">继承列配置</text>
					</view>
					<view v-if="listOptionFieldsSupported && !resolvedConfigColumnId && listForm.optionDetailField" class="editor-row">
						<text class="editor-label">列表筛选也显示辅助字段</text>
						<view class="switch-row">
							<switch :checked="listForm.optionDetailInFilter" color="#007aff" @change="listForm.optionDetailInFilter = $event.detail.value" />
							<text class="editor-static-inline">{{ listForm.optionDetailInFilter ? '开启' : '关闭' }}</text>
						</view>
					</view>
				</view>

				<text class="editor-tip">保存后会写入标准 JSON，例如 `{"tableId":"xxx","table":"yz_user","nameField":"name","whereSql":"","orderBy":""}`。</text>
			</view>

			<view class="editor-preview">
				<text class="editor-label">生成的 JSON</text>
				<text selectable class="editor-preview-text">{{ serializedControlDetail }}</text>
			</view>
		</view>

		<view v-else-if="isSelectPage" class="plain-editor">
			<view class="editor-header">
				<view>
					<text class="editor-title">{{ isMultiSelectPage ? '多选择页配置' : '选择页配置' }}</text>
					<text class="editor-desc">使用 JSON 维护目标页面、按钮文案、显示字段、筛选条件和排序。</text>
				</view>
			</view>

			<view class="level-card">
				<view class="level-grid">
					<view class="editor-row">
						<text class="editor-label">目标页面</text>
						<zxz-uni-data-select
							v-model="selectPageForm.pageId"
							:localdata="configPageOptions"
							filterable
							dataKey="name"
							dataValue="id"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">按钮文案</text>
						<uni-easyinput
							primaryColor="#007aff"
							v-model="selectPageForm.buttonText"
							maxlength="50"
							placeholder="例如 选择"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">显示字段</text>
						<uni-easyinput
							primaryColor="#007aff"
							v-model="selectPageForm.nameField"
							maxlength="100"
							placeholder="例如 title、nick_name，默认 name"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">筛选条件</text>
						<uni-easyinput
							primaryColor="#007aff"
							v-model="selectPageForm.whereSql"
							maxlength="200"
							placeholder="例如 yz_project_id=@current_yz_project_id"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">排序</text>
						<uni-easyinput
							primaryColor="#007aff"
							v-model="selectPageForm.orderBy"
							maxlength="100"
							placeholder="例如 sort_no asc,id desc"
						/>
					</view>
				</view>

				<text class="editor-tip">保存后会写入标准 JSON，例如 `{"pageId":"xxx","buttonText":"选择","nameField":"name","whereSql":"","orderBy":""}`。</text>
			</view>

			<view class="editor-preview">
				<text class="editor-label">生成的 JSON</text>
				<text selectable class="editor-preview-text">{{ serializedControlDetail }}</text>
			</view>
		</view>

		<view v-else-if="isImageUploadControl" class="plain-editor">
			<view class="editor-header">
				<view>
					<text class="editor-title">{{ isMultiImage ? '多图上传配置' : '单图上传配置' }}</text>
					<text class="editor-desc">配置图片上传数量和是否启用 H5 图片裁切，保存后会写回控件明细 JSON。</text>
				</view>
			</view>

			<view class="level-card">
				<view class="level-grid">
					<view v-if="isMultiImage" class="editor-row">
						<text class="editor-label">最多数量</text>
						<uni-easyinput
							primaryColor="#007aff"
							type="number"
							v-model="multiImageForm.limit"
							placeholder="默认 9"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">图片裁切</text>
						<view class="switch-row">
							<switch :checked="imageUploadCropImagesValue" color="#007aff" @change="onImageUploadCropImagesChange" />
							<text class="editor-static-inline">{{ imageUploadCropImagesValue ? '开启' : '关闭' }}</text>
						</view>
					</view>
				</view>

				<text class="editor-tip">默认不裁切；只有显式开启后，H5 图片上传才会进入裁切流程。</text>
			</view>

			<view class="editor-preview">
				<text class="editor-label">生成的 JSON</text>
				<text selectable class="editor-preview-text">{{ serializedControlDetail }}</text>
			</view>
		</view>

		<view v-else-if="isFileLibrary" class="plain-editor">
			<view class="editor-header">
				<view>
					<text class="editor-title">文件库配置</text>
					<text class="editor-desc">配置字段固定访问级别、上传数量、大小和可选后缀，保存后会写回控件明细 JSON。</text>
				</view>
			</view>

			<view class="level-card">
				<view class="level-grid">
					<view class="editor-row">
						<text class="editor-label">访问级别</text>
						<uni-data-select
							v-model="fileLibraryForm.accessMode"
							:localdata="accessModeOptions"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">允许类型</text>
						<uni-data-checkbox multiple v-model="fileLibraryForm.acceptTypes" :localdata="fileLibraryAcceptOptions" />
					</view>

					<view class="editor-row">
						<text class="editor-label">最多数量</text>
						<uni-easyinput
							primaryColor="#007aff"
							type="number"
							v-model="fileLibraryForm.maxCount"
							placeholder="默认 9"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">单文件大小 MB</text>
						<uni-easyinput
							primaryColor="#007aff"
							type="number"
							v-model="fileLibraryForm.maxSizeMb"
							placeholder="默认 50"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">允许后缀</text>
						<uni-easyinput
							primaryColor="#007aff"
							type="textarea"
							:maxlength="-1"
							v-model="fileLibraryForm.extensionsText"
							placeholder="例如 .pdf,.docx；留空表示不限制"
						/>
					</view>

					<view class="editor-row">
						<text class="editor-label">允许复用文件库</text>
						<view class="switch-row">
							<switch :checked="fileLibraryForm.allowLibrary" color="#007aff" @change="onFileLibraryAllowLibraryChange" />
							<text class="editor-static-inline">{{ fileLibraryForm.allowLibrary ? '允许' : '不允许' }}</text>
						</view>
					</view>

					<view class="editor-row">
						<text class="editor-label">图片裁切</text>
						<view class="switch-row">
							<switch :checked="fileLibraryForm.cropImages" color="#007aff" @change="onFileLibraryCropImagesChange" />
							<text class="editor-static-inline">{{ fileLibraryForm.cropImages ? '开启' : '关闭' }}</text>
						</view>
					</view>
				</view>

				<text class="editor-tip">合同等需要鉴权的文件选择“受保护”，普通图片和公开资料选择“公开”。同一个字段内的文件访问级别固定，不混用。</text>
			</view>

			<view class="editor-preview">
				<text class="editor-label">生成的 JSON</text>
				<text selectable class="editor-preview-text">{{ serializedControlDetail }}</text>
			</view>
		</view>

		<view v-else class="plain-editor">
			<text class="editor-desc plain-desc">当前控件类型暂未接入表单化编辑，先保留原始文本模式。</text>
			<uni-easyinput
				primaryColor="#007aff"
				type="textarea"
				:maxlength="-1"
				v-model="plainControlDetail"
				placeholder="请输入控件明细"
			/>
		</view>
	</view>
</template>

<script>
import yzp from "@/common/yzp_runtime/yzp-runtime";
import { isBlankValue, parseJsonWithExactNumbers } from "@/common/yzp_runtime/buttonVisibleRule";
import { readWorkbenchIdentity } from "@/common/menuWorkbench";

const CASCADE_TREE = 'CascadeTree'
const LIST = 'List'
const SELECT_PAGE = 'SelectPage'
const MULTI_SELECT_PAGE = 'MultiSelectPage'
const FILE_LIBRARY = 'FileLibrary'
const IMAGE = 'Image'
const MULTI_IMAGE = 'MultiImage'
const SOURCE_MODE_CROSS_TABLE = 'crossTable'
const SOURCE_MODE_SELF_TREE = 'selfTree'
const DEFAULT_CASCADE_ORDER = 'sort_no asc,id asc'

const CONFIG_COLUMN_DETAIL_URL = '/admin/custom/config_column/control_metadata'
const CONFIG_TABLE_DETAIL_URL = '/admin/auto/config_table/6191083005411328/detail/'
const CONFIG_TABLE_OPTIONS_URL = '/admin/custom/config_column/list_control_tables'
const LIST_OPTION_FIELDS_URL = '/admin/custom/config_column/list_option_detail_fields'
const SELECT_PAGE_OPTIONS_URL = '/admin/custom/config_column/select_page_options'
const EMPTY_CONFIG_OPTIONS = [{ id: '', name: '--', value: '', text: '--' }]

let uidSeed = 0

function nextUid() {
	uidSeed += 1
	return `cascade-level-${Date.now()}-${uidSeed}`
}

function createEmptyLevel() {
	return {
		uid: nextUid(),
		label: '',
		table: '',
		idField: 'id',
		nameField: 'name',
		parentField: '',
		orderBy: DEFAULT_CASCADE_ORDER
	}
}

function createEmptySelfTree() {
	return {
		label: '',
		table: '',
		idField: 'id',
		nameField: 'name',
		parentField: '',
		orderBy: DEFAULT_CASCADE_ORDER,
		rootMode: 'blank',
		filterMatchMode: 'selfAndDescendants'
	}
}

function createDefaultCascadeForm() {
	return {
		sourceMode: SOURCE_MODE_CROSS_TABLE,
		displayJoiner: '/',
		levels: [createEmptyLevel(), createEmptyLevel()],
		selfTree: createEmptySelfTree()
	}
}

function createDefaultSelectPageForm() {
	return {
		pageId: '',
		buttonText: '',
		nameField: 'name',
		whereSql: '',
		orderBy: ''
	}
}

function createDefaultListForm() {
	return {
		tableId: '',
		table: '',
		nameField: 'name',
		whereSql: '',
		orderBy: '',
		optionDetailField: '',
		optionDetailOverride: false,
		optionDetailInFilter: false
	}
}

// 历史文字和缺省定义不参与页面覆盖，原对象中的未知字段可随编辑保留。
function readRelationDefinition(detail) {
	try {
		const value = JSON.parse(detail)
		if (!value || typeof value !== 'object' || Array.isArray(value)) return {}
		// 历史目标 ID 可能是 JSON 数字。只将这两个顶层标识按原数字词元转成字符串。
		const numberIds = ['pageId', 'tableId'].filter(key => typeof value[key] === 'number')
		if (numberIds.length) {
			const exact = parseJsonWithExactNumbers(detail)
			for (const key of numberIds) value[key] = exact[key]
		}
		return value
	} catch (error) {
		return {}
	}
}

function createDefaultFileLibraryForm() {
	return {
		accessMode: 'PUBLIC',
		acceptTypes: ['image', 'file', 'video'],
		maxCount: 9,
		maxSizeMb: 50,
		extensionsText: '',
		allowLibrary: true,
		cropImages: false
	}
}

function createDefaultImageUploadForm() {
	return {
		cropImages: false
	}
}

function createDefaultMultiImageForm() {
	return {
		limit: 9,
		cropImages: false
	}
}

export default {
	name: 'YzpControlDetailEditor',
	props: {
		entity: {
			type: Object,
			default: () => ({})
		},
		recordId: {
			type: String,
			default: ''
		},
		controlKind: {
			type: String,
			default: ''
		},
		columnName: {
			type: String,
			default: ''
		},
		columnType: {
			type: String,
			default: ''
		}
	},
	data() {
		return {
			isSyncing: false,
			plainControlDetail: '',
			cascadeForm: createDefaultCascadeForm(),
			listForm: createDefaultListForm(),
			selectPageForm: createDefaultSelectPageForm(),
			fileLibraryForm: createDefaultFileLibraryForm(),
			imageUploadForm: createDefaultImageUploadForm(),
			multiImageForm: createDefaultMultiImageForm(),
			fetchedColumnMeta: {
				controlKind: '',
				columnName: '',
				columnType: '',
				name: '',
				controlDetail: '',
				linkConfigPageId: ''
			},
			lastFetchedConfigColumnId: '',
			lastFetchedColumnIdentity: '',
			columnMetadataRead: 0,
			configOptionsRequest: null,
			controlEditorClosed: false,
			listOptionFieldsSupported: false,
			listOptionFields: [],
			listDisplayFields: [],
			keepListDisplayFieldInput: false,
			listOptionDetailInheritance: null,
			listOptionFieldsRequest: 0,
			sourceModeOptions: [
				{ value: SOURCE_MODE_CROSS_TABLE, text: '异表多级' },
				{ value: SOURCE_MODE_SELF_TREE, text: '同表递归' }
			],
			rootModeOptions: [
				{ value: 'blank', text: '空值为根节点' }
			],
			filterMatchModeOptions: [
				{ value: 'selfAndDescendants', text: '命中本级和下级' },
				{ value: 'exact', text: '仅精确命中' }
			],
			accessModeOptions: [
				{ value: 'PUBLIC', text: '公开' },
				{ value: 'PROTECTED', text: '受保护' }
			],
			fileLibraryAcceptOptions: [
				{ value: 'image', text: '图片' },
				{ value: 'file', text: '文件' },
				{ value: 'video', text: '视频' }
			]
		}
	},
	computed: {
		// 复用详情组件时，旧字段回显不会参与新字段的控件类型、标题或明细。
		currentColumnMeta() {
			return this.controlMetadataColumnId && this.controlMetadataColumnId === this.lastFetchedConfigColumnId &&
				this.columnMetadataIdentity() === this.lastFetchedColumnIdentity ? this.fetchedColumnMeta : null
		},
		resolvedControlKind() {
			if (this.controlKind) {
				return this.controlKind
			}
			if (this.entity && this.entity.controlKind) {
				return this.entity.controlKind
			}
			if (this.currentColumnMeta?.controlKind) {
				return this.currentColumnMeta.controlKind
			}
			return this.inferControlKind(this.entity && this.entity.controlDetail)
		},
		isCascadeTree() {
			return this.resolvedControlKind === CASCADE_TREE
		},
		isListControl() {
			return this.resolvedControlKind === LIST
		},
		listOptionFieldsRequestKey() {
			if (!this.isListControl) return ''
			// 已提交给外层编辑器的表 ID 和物理表名成对查询，避免 v-model 先更新时混用前后两张表。
			const detail = this.entity?.controlDetail || ''
			const { page, tableId, table } = this.readListTarget(detail)
			const pageControlDetail = Object.prototype.hasOwnProperty.call(page, 'pageId') ? detail : null
			const columnForm = !this.resolvedConfigColumnId
			if (columnForm && !tableId && !table && pageControlDetail == null) return ''
			return JSON.stringify([this.resolvedConfigColumnId || this.recordId || this.entity?.id || '', tableId, table, pageControlDetail, columnForm])
		},
		useListDisplayFieldPicker() {
			return !this.resolvedConfigColumnId && this.listOptionFieldsSupported &&
				!this.keepListDisplayFieldInput && this.listDisplayFields.length > 0
		},
		listDisplayFieldOptions() {
			const options = this.listDisplayFields.map(({ value, text }) => ({
				value,
				text: text && text !== value ? `${text}（${value}）` : value
			}))
			// 旧值仍可回显；切换目标表后只允许从新表候选中选择。
			const current = this.listForm.nameField
			if (current && !options.some(option => option.value === current)) {
				options.unshift({ value: current, text: current, disable: true })
			}
			return options
		},
		isSelectPage() {
			return this.resolvedControlKind === SELECT_PAGE || this.resolvedControlKind === MULTI_SELECT_PAGE
		},
		isMultiSelectPage() {
			return this.resolvedControlKind === MULTI_SELECT_PAGE
		},
		currentConfigOptions() {
			const request = this.configOptionsRequest
			return request && request.kind === this.resolvedControlKind && request.identity === this.columnMetadataIdentity()
				? request.options ?? EMPTY_CONFIG_OPTIONS : EMPTY_CONFIG_OPTIONS
		},
		configTableOptions() {
			return this.isListControl ? this.currentConfigOptions : EMPTY_CONFIG_OPTIONS
		},
		configPageOptions() {
			return this.isSelectPage ? this.currentConfigOptions : EMPTY_CONFIG_OPTIONS
		},
		isFileLibrary() {
			return this.resolvedControlKind === FILE_LIBRARY
		},
		isImageUploadControl() {
			return this.resolvedControlKind === IMAGE || this.resolvedControlKind === MULTI_IMAGE
		},
		isMultiImage() {
			return this.resolvedControlKind === MULTI_IMAGE
		},
		imageUploadCropImagesValue() {
			return this.isMultiImage ? this.multiImageForm.cropImages === true : this.imageUploadForm.cropImages === true
		},
		isSelfTreeMode() {
			return this.cascadeForm.sourceMode === SOURCE_MODE_SELF_TREE
		},
		isCrossTableMode() {
			return !this.isSelfTreeMode
		},
		serializedControlDetail() {
			if (!this.isCascadeTree) {
				if (this.isListControl) {
					return this.buildListPayload()
				}
				if (this.isSelectPage) {
					return this.buildSelectPagePayload()
				}
				if (this.isFileLibrary) {
					return this.buildFileLibraryPayload()
				}
				if (this.isImageUploadControl) {
					return this.isMultiImage ? this.buildMultiImagePayload() : this.buildImageUploadPayload()
				}
				return this.plainControlDetail || ''
			}
			return JSON.stringify(this.buildCascadePayload())
		},
		resolvedFieldTitle() {
			if (this.entity && this.entity.name) {
				return this.entity.name
			}
			if (this.currentColumnMeta?.name) {
				return this.currentColumnMeta.name
			}
			return ''
		},
		resolvedConfigColumnId() {
			if (this.entity && this.entity.configColumnId) {
				return this.entity.configColumnId
			}
			return ''
		},
		controlMetadataColumnId() {
			const kind = this.controlKind || this.entity?.controlKind
			if (!kind) return this.resolvedConfigColumnId
			// 表字段使用原详情页的记录 ID，页面字段沿用 configColumnId。
			return (kind === SELECT_PAGE || kind === MULTI_SELECT_PAGE) && /^[1-9]\d*$/.test(this.recordId) ? this.recordId : ''
		}
	},
	watch: {
		'entity.controlDetail': {
			immediate: true,
			handler() {
				this.syncFromEntity()
			}
		},
		resolvedControlKind: {
			immediate: true,
			handler() {
				this.ensureConfigOptions()
				this.syncFromEntity()
			}
		},
		controlMetadataColumnId: {
			immediate: true,
			handler(configColumnId) {
				this.ensureConfigColumnMeta(configColumnId)
				this.ensureConfigOptions()
				this.syncFromEntity()
			}
		},
		listOptionFieldsRequestKey: {
			immediate: true,
			handler(key) {
				this.loadListOptionFields(key)
			}
		},
		plainControlDetail() {
			if (this.isSyncing || this.isCascadeTree || this.isListControl || this.isSelectPage || this.isFileLibrary || this.isImageUploadControl) {
				return
			}
			this.emitEntity(this.plainControlDetail)
		},
		listForm: {
			deep: true,
			handler() {
				if (this.isSyncing || !this.isListControl) {
					return
				}
				this.emitEntity(this.serializedControlDetail)
			}
		},
		cascadeForm: {
			deep: true,
			handler() {
				if (this.isSyncing || !this.isCascadeTree) {
					return
				}
				this.emitEntity(this.serializedControlDetail)
			}
		},
		selectPageForm: {
			deep: true,
			handler() {
				if (this.isSyncing || !this.isSelectPage) {
					return
				}
				this.emitEntity(this.serializedControlDetail)
			}
		},
		fileLibraryForm: {
			deep: true,
			handler() {
				if (this.isSyncing || !this.isFileLibrary) {
					return
				}
				this.emitEntity(this.serializedControlDetail)
			}
		},
		imageUploadForm: {
			deep: true,
			handler() {
				if (this.isSyncing || !this.isImageUploadControl || this.isMultiImage) {
					return
				}
				this.emitEntity(this.serializedControlDetail)
			}
		},
		multiImageForm: {
			deep: true,
			handler() {
				if (this.isSyncing || !this.isMultiImage) {
					return
				}
				this.emitEntity(this.serializedControlDetail)
			}
		}
	},
	beforeUnmount() {
		this.controlEditorClosed = true
		this.columnMetadataRead++
		this.listOptionFieldsRequest++
		this.configOptionsRequest = null
	},
	methods: {
		columnMetadataIdentity() {
			return readWorkbenchIdentity(key => uni.getStorageSync(key))
		},
		inferControlKind(controlDetail) {
			if (!controlDetail) {
				return ''
			}
			try {
				const parsed = JSON.parse(controlDetail)
				if (parsed && (Array.isArray(parsed.levels) || parsed.sourceMode === SOURCE_MODE_SELF_TREE || parsed.selfTree)) {
					return CASCADE_TREE
				}
				if (parsed && (parsed.tableId || parsed.table)) {
					return LIST
				}
				if (parsed && parsed.pageId) {
					return SELECT_PAGE
				}
				if (parsed && (parsed.accessMode || parsed.maxCount || parsed.maxSizeMb || parsed.allowLibrary !== undefined)) {
					return FILE_LIBRARY
				}
				if (parsed && parsed.limit !== undefined) {
					return MULTI_IMAGE
				}
				if (parsed && parsed.cropImages !== undefined) {
					return IMAGE
				}
			} catch (error) {
				return ''
			}
			return ''
		},
		/** 从真实项目字段读取继承配置，专用接口验证父表，不依赖当前页面的 parentId。 */
		ensureConfigColumnMeta(configColumnId) {
			if (configColumnId !== this.controlMetadataColumnId) return
			if (!configColumnId) {
				this.columnMetadataRead++
				this.lastFetchedConfigColumnId = ''
				this.lastFetchedColumnIdentity = ''
				this.fetchedColumnMeta = {
					controlKind: '',
					columnName: '',
					columnType: '',
					name: '',
					controlDetail: '',
					linkConfigPageId: ''
				}
				return
			}
			const identity = this.columnMetadataIdentity()
			if (this.lastFetchedColumnIdentity !== identity) this.lastFetchedConfigColumnId = ''
			if (configColumnId === this.lastFetchedConfigColumnId && this.fetchedColumnMeta.controlKind) return
			const request = ++this.columnMetadataRead
			const current = () => this.columnMetadataRead === request && this.controlMetadataColumnId === configColumnId &&
				this.columnMetadataIdentity() === identity
			yzp.request({
				url: CONFIG_COLUMN_DETAIL_URL,
				method: 'POST',
				data: { id: configColumnId },
				sendSessionId: true,
				isCurrent: current,
				success: res => {
					if (!current() || res.code !== 200 || !res.data) return
					this.lastFetchedConfigColumnId = configColumnId
					this.lastFetchedColumnIdentity = identity
					this.fetchedColumnMeta = {
						controlKind: res.data.controlKind || '',
						columnName: res.data.columnName || '',
						columnType: res.data.columnType || '',
						name: res.data.name || '',
						controlDetail: res.data.controlDetail || '',
						linkConfigPageId: res.data.linkConfigPageId || ''
					}
					// 同控件类型换字段时也刷新继承明细，用户已有的页面覆盖优先。
					this.syncFromEntity()
				}
			})
		},
		/** 保留原候选接口和空选项，只公开本控件类型及当前工作区的候选。 */
		ensureConfigOptions() {
			const kind = this.resolvedControlKind
			const tableOptions = kind === LIST
			if (!tableOptions && !this.isSelectPage) {
				this.configOptionsRequest = null
				return
			}

			const identity = this.columnMetadataIdentity()
			const previous = this.configOptionsRequest
			if (previous?.kind === kind && previous.identity === identity && (previous.pending || previous.options)) return
			this.configOptionsRequest = { kind, identity, pending: true, options: null }
			const request = this.configOptionsRequest
			const active = () => this.configOptionsRequest === request
			const current = () => active() && this.resolvedControlKind === kind && this.columnMetadataIdentity() === identity
			const finish = () => { if (active()) request.pending = false }
			const task = yzp.request({
				url: tableOptions ? CONFIG_TABLE_OPTIONS_URL : SELECT_PAGE_OPTIONS_URL,
				data: tableOptions ? {} : { controlKind: kind },
				sendSessionId: true,
				method: 'POST',
				isCurrent: current,
				success: res => {
					if (current() && res.code === 200 && Array.isArray(res.data)) {
						request.options = EMPTY_CONFIG_OPTIONS.concat(res.data)
					}
				},
				complete: finish
			})
			// 登录已失效等情况不会创建请求任务，也没有 complete 回调。
			if (!task) finish()
		},
		// 只处理当前来源字段及目标的本次响应，切换工作区、表或页后忽略旧响应。
		loadListOptionFields(key) {
			const request = ++this.listOptionFieldsRequest
			const identity = this.columnMetadataIdentity()
			const current = () => request === this.listOptionFieldsRequest && key === this.listOptionFieldsRequestKey &&
				this.columnMetadataIdentity() === identity
			this.listOptionFields = []
			this.listDisplayFields = []
			this.keepListDisplayFieldInput = false
			this.listOptionFieldsSupported = false
			if (!key) return
			const [configColumnId, tableId, table, pageControlDetail, columnForm] = JSON.parse(key)
			yzp.request({
				url: LIST_OPTION_FIELDS_URL,
				data: { configColumnId, tableId, table, ...(columnForm ? { columnForm } : {}),
					...(pageControlDetail != null ? { pageControlDetail } : {}) },
				sendSessionId: true,
				method: 'POST',
				isCurrent: current,
				success: res => {
					if (!current() || res.code !== 200 || !res.data) return
					this.listOptionFields = res.data.fields || []
					this.listDisplayFields = res.data.displayFields || []
					this.keepListDisplayFieldInput = res.data.keepDisplayFieldInput === true
					this.listOptionFieldsSupported = res.data.supported === true
					if (!columnForm && typeof res.data.inheritedOptionDetailField === 'string') {
						// 只纠正当前字典的继承回显，不覆盖待提交的筛选、排序或显式辅助值。
						const before = this.parseListForm(this.entity?.controlDetail)
						this.listOptionDetailInheritance = { key, identity, field: res.data.inheritedOptionDetailField }
						if (!before.optionDetailOverride && !this.listForm.optionDetailOverride &&
							this.listForm.optionDetailField === before.optionDetailField &&
							this.listForm.optionDetailField !== res.data.inheritedOptionDetailField) {
							this.isSyncing = true
							this.listForm.optionDetailField = res.data.inheritedOptionDetailField
							this.$nextTick(() => { this.isSyncing = false })
						}
					}
				}
			})
		},
		// 页面主动清空时保留空值，防止再次从表字段继承。
		onListOptionDetailChange() {
			if (this.resolvedConfigColumnId) this.listForm.optionDetailOverride = true
			if (!this.listForm.optionDetailField) this.listForm.optionDetailInFilter = false
		},
		// 详情请求只补回显。切换记录或目标后，旧回执不能改动当前表单。
		syncSelectedConfigTableMeta(tableId) {
			if (!tableId) return
			const form = this.listForm
			const entity = this.entity
			const sourceId = this.resolvedConfigColumnId
			const identity = this.columnMetadataIdentity()
			const current = () => !this.controlEditorClosed && this.isListControl && this.entity === entity &&
				this.resolvedConfigColumnId === sourceId && this.listForm === form && form.tableId === tableId &&
				this.columnMetadataIdentity() === identity
			if (!current()) return
			yzp.request({
				url: CONFIG_TABLE_DETAIL_URL + tableId,
				sendSessionId: true,
				isCurrent: current,
				success: (res) => {
					if (!current() || res.code !== 200 || !res.data) return
					const nextTable = res.data.tableName || ''
					if (form.table === nextTable) return
					this.isSyncing = true
					form.table = nextTable
					this.$nextTick(() => { this.isSyncing = false })
				}
			})
		},
		// 原选择器返回同一条候选的 ID 和表名，直接同步这两个值再通知外层编辑器。
		onListTableChange(event) {
			const tableId = event?.id ? String(event.id) : ''
			if (tableId && this.resolvedConfigColumnId && tableId === this.parseListForm(this.entity?.controlDetail).tableId) return
			if (tableId && !event.tableName) {
				this.syncFromEntity()
				return
			}
			this.listForm.tableId = tableId
			this.listForm.table = event?.tableName || ''
			this.listForm.optionDetailField = ''
			this.listForm.optionDetailOverride = false
			this.listForm.optionDetailInFilter = false
			this.emitEntity(this.buildListPayload(true))
		},
		syncFromEntity() {
			const controlDetail = (this.entity && this.entity.controlDetail) || ''
			const metadata = this.currentColumnMeta
			const inherited = metadata?.controlKind === this.resolvedControlKind ? metadata.controlDetail : ''
			const resolvedUploadDetail = controlDetail || inherited
			if (!this.isCascadeTree && !this.isListControl && !this.isSelectPage && !this.isFileLibrary && !this.isImageUploadControl) {
				if (controlDetail === this.plainControlDetail) {
					return
				}
				this.isSyncing = true
				this.plainControlDetail = controlDetail
				this.$nextTick(() => {
					this.isSyncing = false
				})
				return
			}
			if (this.isImageUploadControl) {
				if (this.isMultiImage) {
					const nextForm = this.parseMultiImageForm(resolvedUploadDetail)
					const nextSerialized = this.serializeMultiImageFormForCompare(nextForm)
					const currentSerialized = this.serializeMultiImageFormForCompare(this.multiImageForm)
					if (nextSerialized === currentSerialized) {
						return
					}
					this.isSyncing = true
					this.multiImageForm = nextForm
					this.$nextTick(() => {
						this.isSyncing = false
					})
					return
				}
				const nextForm = this.parseImageUploadForm(resolvedUploadDetail)
				const nextSerialized = this.serializeImageUploadFormForCompare(nextForm)
				const currentSerialized = this.serializeImageUploadFormForCompare(this.imageUploadForm)
				if (nextSerialized === currentSerialized) {
					return
				}
				this.isSyncing = true
				this.imageUploadForm = nextForm
				this.$nextTick(() => {
					this.isSyncing = false
				})
				return
			}
			if (this.isFileLibrary) {
				const nextForm = this.parseFileLibraryForm(resolvedUploadDetail)
				const nextSerialized = this.serializeFileLibraryFormForCompare(nextForm)
				const currentSerialized = this.serializeFileLibraryFormForCompare(this.fileLibraryForm)
				if (nextSerialized === currentSerialized) {
					return
				}
				this.isSyncing = true
				this.fileLibraryForm = nextForm
				this.$nextTick(() => {
					this.isSyncing = false
				})
				return
			}
			if (this.isListControl) {
				const nextForm = this.parseListForm(controlDetail)
				const nextSerialized = this.serializeListFormForCompare(nextForm)
				const currentSerialized = this.serializeListFormForCompare(this.listForm)
				if (nextSerialized === currentSerialized) {
					return
				}
				this.isSyncing = true
				this.listForm = nextForm
				this.$nextTick(() => {
					this.isSyncing = false
					this.syncSelectedConfigTableMeta(nextForm.tableId)
				})
				return
			}
			if (this.isSelectPage) {
				const nextForm = this.parseSelectPageForm(controlDetail)
				const nextSerialized = this.serializeSelectPageFormForCompare(nextForm)
				const currentSerialized = this.serializeSelectPageFormForCompare(this.selectPageForm)
				if (nextSerialized === currentSerialized) {
					return
				}
				this.isSyncing = true
				this.selectPageForm = nextForm
				this.$nextTick(() => {
					this.isSyncing = false
				})
				return
			}

			const nextForm = this.parseCascadeForm(controlDetail || inherited)
			const nextSerialized = this.serializeCascadeFormForCompare(nextForm)
			const currentSerialized = this.serializeCascadeFormForCompare(this.cascadeForm)
			if (nextSerialized === currentSerialized) {
				return
			}
			this.isSyncing = true
			this.cascadeForm = nextForm
			this.$nextTick(() => {
				this.isSyncing = false
			})
		},
		// 候选请求与表单使用同一目标声明；读取目标不依赖候选回执。
		readListTarget(controlDetail) {
			const page = readRelationDefinition(controlDetail)
			const inherited = this.resolvedConfigColumnId ? this.currentColumnMeta?.controlDetail : ''
			const base = readRelationDefinition(inherited)
			return { page, base, tableId: page.tableId || base.tableId || '',
				table: page.table || (page.tableId ? '' : base.table) || '' }
		},
		parseListForm(controlDetail) {
			const { page, base, tableId, table } = this.readListTarget(controlDetail)
			const effective = { ...base, ...page }
			const pageField = !!this.resolvedConfigColumnId
			const optionDetailOverride = pageField && Object.prototype.hasOwnProperty.call(page, 'optionDetailField')
			const sameTarget = (!page.tableId || !base.tableId || page.tableId === base.tableId) &&
				(!page.table || !base.table || page.table === base.table)
			const proof = this.listOptionDetailInheritance
			const verified = proof && proof.key === this.listOptionFieldsRequestKey && proof.identity === this.columnMetadataIdentity()
			const inheritedDetail = verified ? proof.field : sameTarget ? base.optionDetailField || '' : ''
			const optionDetailField = !pageField || optionDetailOverride ? page.optionDetailField || '' : inheritedDetail
			return {
				tableId,
				table,
				nameField: page.nameField || base.nameField || 'name',
				whereSql: effective.whereSql || '',
				orderBy: effective.orderBy || '',
				optionDetailField,
				optionDetailOverride,
				optionDetailInFilter: !pageField && !!optionDetailField && page.optionDetailInFilter === true
			}
		},
		serializeListFormForCompare(form) {
			if (!form) {
				return ''
			}
			const payload = {
				tableId: form.tableId || '',
				table: form.table || '',
				nameField: form.nameField || 'name',
				whereSql: form.whereSql || '',
				orderBy: form.orderBy || ''
			}
			return JSON.stringify({ ...payload, optionDetailField: form.optionDetailField || '',
				optionDetailOverride: form.optionDetailOverride === true, optionDetailInFilter: form.optionDetailInFilter === true })
		},
		parseSelectPageForm(controlDetail) {
			const form = createDefaultSelectPageForm()
			const page = readRelationDefinition(controlDetail)
			// 回执必须对应当前字段和类型。编辑表字段时只取旧关联，不继承该记录之前的明细。
			const current = this.currentColumnMeta
			const metadata = this.resolvedControlKind === current?.controlKind ? current : null
			const inherited = this.resolvedConfigColumnId && metadata ? readRelationDefinition(metadata.controlDetail) : {}
			for (const key of Object.keys(form)) {
				const value = [page[key], inherited[key]].find(item =>
					(typeof item === 'string' || typeof item === 'number') && !isBlankValue(item))
				if (value !== undefined) form[key] = String(value)
			}
			if (!form.pageId && metadata?.linkConfigPageId) form.pageId = metadata.linkConfigPageId
			return form
		},
		serializeSelectPageFormForCompare(form) {
			if (!form) {
				return ''
			}
			return JSON.stringify({
				pageId: form.pageId || '',
				buttonText: form.buttonText || '',
				nameField: form.nameField || 'name',
				whereSql: form.whereSql || '',
				orderBy: form.orderBy || ''
			})
		},
		parseCascadeForm(controlDetail) {
			if (!controlDetail) {
				return createDefaultCascadeForm()
			}
			try {
				const parsed = JSON.parse(controlDetail)
				const sourceMode = parsed.sourceMode === SOURCE_MODE_SELF_TREE || (parsed.selfTree && !(Array.isArray(parsed.levels) && parsed.levels.length))
					? SOURCE_MODE_SELF_TREE
					: SOURCE_MODE_CROSS_TABLE
				const levels = Array.isArray(parsed.levels) ? parsed.levels : []
				const nextForm = createDefaultCascadeForm()
				nextForm.sourceMode = sourceMode
				nextForm.displayJoiner = parsed.displayJoiner || '/'
				if (sourceMode === SOURCE_MODE_SELF_TREE) {
					nextForm.selfDefinition = parsed
					for (const [field, defaultValue] of Object.entries(nextForm.selfTree)) {
						nextForm.selfTree[field] = parsed.selfTree?.[field] || defaultValue
					}
				} else {
					nextForm.crossDefinition = parsed
				}
				if (levels.length) {
					nextForm.levels = levels.map((level, index) => ({
						uid: this.getLevelUidByIndex(index),
						definition: level,
						originalRoot: index === 0,
						label: this.getCascadeLevelLabel(parsed, level),
						table: level.table || '',
						idField: level.idField || 'id',
						nameField: level.nameField || 'name',
						parentField: index === 0 ? '' : (level.parentField || ''),
						orderBy: level.orderBy || DEFAULT_CASCADE_ORDER
					}))
				}
				return nextForm
			} catch (error) {
				return createDefaultCascadeForm()
			}
		},
		serializeCascadeFormForCompare(form) {
			if (!form) {
				return ''
			}
			return JSON.stringify({
				sourceMode: form.sourceMode || SOURCE_MODE_CROSS_TABLE,
				displayJoiner: form.displayJoiner || '/',
				crossDefinition: form.crossDefinition || null,
				selfDefinition: form.selfDefinition || null,
				selfTree: form.selfTree,
				levels: Array.isArray(form.levels)
					? form.levels.map((level, index) => ({
						label: level && level.label ? level.label : '',
						table: level && level.table ? level.table : '',
						idField: level && level.idField ? level.idField : 'id',
						nameField: level && level.nameField ? level.nameField : 'name',
						parentField: index === 0 ? '' : (level && level.parentField ? level.parentField : ''),
						orderBy: level && level.orderBy ? level.orderBy : DEFAULT_CASCADE_ORDER
					}))
					: []
			})
		},
		getLevelUidByIndex(index) {
			const currentLevels = Array.isArray(this.cascadeForm.levels) ? this.cascadeForm.levels : []
			if (currentLevels[index] && currentLevels[index].uid) {
				return currentLevels[index].uid
			}
			return nextUid()
		},
		buildCascadePayload() {
			const crossDefinition = this.isCrossTableMode ? this.cascadeForm.crossDefinition : null
			const selfDefinition = this.isSelfTreeMode ? this.cascadeForm.selfDefinition : null
			const payload = { ...(selfDefinition || crossDefinition) }
			const displayJoiner = this.cascadeForm.displayJoiner || '/'
			if (!selfDefinition || displayJoiner !== (selfDefinition.displayJoiner || '/')) {
				payload.displayJoiner = displayJoiner
			}
			if (!crossDefinition || Object.prototype.hasOwnProperty.call(crossDefinition, 'sourceMode')) {
				payload.sourceMode = this.cascadeForm.sourceMode || SOURCE_MODE_CROSS_TABLE
			}
			if (this.isSelfTreeMode) {
				const originalTree = selfDefinition?.selfTree
				const form = this.cascadeForm.selfTree
				payload.selfTree = { ...originalTree }
				// 默认值供表单显示，未改字段沿用原定义，以免引入候选表不存在的排序列。
				for (const [field, defaultValue] of Object.entries(createEmptySelfTree())) {
					if (originalTree && form[field] === (originalTree[field] || defaultValue)) continue
					payload.selfTree[field] = field === 'label' ? this.getResolvedSelfTreeLabel()
						: form[field] || (field === 'orderBy' ? '' : defaultValue)
				}
				return payload
			}

			const labels = []
			payload.levels = this.cascadeForm.levels.map((level, index) => {
				// 原模板只编辑可见字段，层标识、前缀及显式属性映射随该层原样保存。
				const definition = level.definition
				const currentLevel = {
					...definition,
					table: level.table || '',
					parentField: index === 0 ? null : (level.parentField || '')
				}
				if (index === 0 && level.originalRoot) {
					currentLevel.parentField = definition.parentField
				}
				if (!definition || level.idField !== (definition.idField || 'id')) {
					currentLevel.idField = level.idField || 'id'
				}
				if (!definition || level.nameField !== (definition.nameField || 'name')) {
					currentLevel.nameField = level.nameField || 'name'
				}
				// 未编辑排序时保留原缺省值，避免把表单提示写成目标表不存在的排序列。
				if (!definition || level.orderBy !== (definition.orderBy || DEFAULT_CASCADE_ORDER)) {
					currentLevel.orderBy = level.orderBy || ''
				}
				const levelKey = this.getCascadeLevelKey(currentLevel)
				if (levelKey && level.label) {
					labels.push([levelKey, level.label])
				}
				return currentLevel
			})
			payload.labels = Object.fromEntries(labels)
			return payload
		},
		buildListPayload(targetTableChanged = false) {
			const current = this.entity?.controlDetail
			const payload = readRelationDefinition(current)
			const { optionDetailField, optionDetailOverride, optionDetailInFilter, ...nextOptions } =
				JSON.parse(this.serializeListFormForCompare(this.listForm))
			if (!this.resolvedConfigColumnId) {
				delete payload.optionDetailField
				delete payload.optionDetailInFilter
				if (optionDetailField) payload.optionDetailField = optionDetailField
				if (optionDetailField && optionDetailInFilter) payload.optionDetailInFilter = true
				return JSON.stringify({ ...payload, ...nextOptions })
			}
			// 页面只保存实际改动，保留原覆盖值以及仍从表字段继承的配置。
			const existing = this.parseListForm(current)
			const saveTableName = targetTableChanged || nextOptions.tableId !== existing.tableId
			for (const [key, value] of Object.entries(nextOptions)) {
				// 仅在换表时保存配套表名，普通回显查询不产生页面覆盖。
				if ((key !== 'table' || saveTableName) && value !== existing[key]) payload[key] = value
			}
			if (targetTableChanged) delete payload.optionDetailField
			else if (optionDetailField !== existing.optionDetailField || optionDetailOverride !== existing.optionDetailOverride)
				payload.optionDetailField = optionDetailField
			return JSON.stringify(payload)
		},
		buildSelectPagePayload() {
			const current = this.entity?.controlDetail
			const payload = readRelationDefinition(current)
			// 保存时只写实际改动，避免把显示中的继承值固化为页面覆盖。
			for (const [key, previous] of Object.entries(this.parseSelectPageForm(current))) {
				const next = this.selectPageForm[key] ?? ''
				if (next !== previous) payload[key] = next
			}
			return JSON.stringify(payload)
		},
		/**
		 * 解析单图上传控件配置，默认不启用裁切。
		 */
		parseImageUploadForm(controlDetail) {
			const nextForm = createDefaultImageUploadForm()
			if (!controlDetail) {
				return nextForm
			}
			try {
				const parsed = JSON.parse(controlDetail)
				nextForm.cropImages = parsed && parsed.cropImages === true
				return nextForm
			} catch (error) {
				return nextForm
			}
		},
		serializeImageUploadFormForCompare(form) {
			if (!form) {
				return ''
			}
			return JSON.stringify({
				cropImages: form.cropImages === true
			})
		},
		buildImageUploadPayload() {
			return JSON.stringify({
				cropImages: this.imageUploadForm.cropImages === true
			})
		},
		/**
		 * 解析多图上传控件配置；旧纯数字不再兼容，回落默认数量 9。
		 */
		parseMultiImageForm(controlDetail) {
			const nextForm = createDefaultMultiImageForm()
			if (!controlDetail) {
				return nextForm
			}
			try {
				const parsed = JSON.parse(controlDetail)
				nextForm.limit = parsed && Number(parsed.limit) > 0 ? Number(parsed.limit) : 9
				nextForm.cropImages = parsed && parsed.cropImages === true
				return nextForm
			} catch (error) {
				return nextForm
			}
		},
		serializeMultiImageFormForCompare(form) {
			if (!form) {
				return ''
			}
			return JSON.stringify({
				limit: Number(form.limit) > 0 ? Number(form.limit) : 9,
				cropImages: form.cropImages === true
			})
		},
		buildMultiImagePayload() {
			return JSON.stringify({
				limit: Number(this.multiImageForm.limit) > 0 ? Number(this.multiImageForm.limit) : 9,
				cropImages: this.multiImageForm.cropImages === true
			})
		},
		/**
		 * 解析 FileLibrary 控件配置，兼容旧的空配置并补齐后端默认值。
		 */
		parseFileLibraryForm(controlDetail) {
			const nextForm = createDefaultFileLibraryForm()
			if (!controlDetail) {
				return nextForm
			}
			try {
				const parsed = JSON.parse(controlDetail)
				const accept = parsed && parsed.accept ? String(parsed.accept) : 'image,file,video'
				nextForm.accessMode = parsed && parsed.accessMode === 'PROTECTED' ? 'PROTECTED' : 'PUBLIC'
				nextForm.acceptTypes = accept.split(',').map(item => item.trim()).filter(item => item)
				nextForm.maxCount = parsed && Number(parsed.maxCount) > 0 ? Number(parsed.maxCount) : 9
				nextForm.maxSizeMb = parsed && Number(parsed.maxSizeMb) > 0 ? Number(parsed.maxSizeMb) : 50
				nextForm.extensionsText = Array.isArray(parsed.extensions) ? parsed.extensions.join(',') : ''
				nextForm.allowLibrary = !(parsed && parsed.allowLibrary === false)
				nextForm.cropImages = parsed && parsed.cropImages === true
				return nextForm
			} catch (error) {
				return nextForm
			}
		},
		serializeFileLibraryFormForCompare(form) {
			if (!form) {
				return ''
			}
			return JSON.stringify({
				accessMode: form.accessMode === 'PROTECTED' ? 'PROTECTED' : 'PUBLIC',
				accept: this.normalizeFileLibraryAcceptTypes(form.acceptTypes).join(','),
				maxCount: Number(form.maxCount) > 0 ? Number(form.maxCount) : 9,
				maxSizeMb: Number(form.maxSizeMb) > 0 ? Number(form.maxSizeMb) : 50,
				extensions: this.parseFileLibraryExtensions(form.extensionsText),
				allowLibrary: form.allowLibrary !== false,
				cropImages: form.cropImages === true
			})
		},
		buildFileLibraryPayload() {
			return JSON.stringify({
				accessMode: this.fileLibraryForm.accessMode === 'PROTECTED' ? 'PROTECTED' : 'PUBLIC',
				accept: this.normalizeFileLibraryAcceptTypes(this.fileLibraryForm.acceptTypes).join(','),
				maxCount: Number(this.fileLibraryForm.maxCount) > 0 ? Number(this.fileLibraryForm.maxCount) : 9,
				maxSizeMb: Number(this.fileLibraryForm.maxSizeMb) > 0 ? Number(this.fileLibraryForm.maxSizeMb) : 50,
				extensions: this.parseFileLibraryExtensions(this.fileLibraryForm.extensionsText),
				allowLibrary: this.fileLibraryForm.allowLibrary !== false,
				cropImages: this.fileLibraryForm.cropImages === true
			})
		},
		normalizeFileLibraryAcceptTypes(acceptTypes) {
			const values = Array.isArray(acceptTypes) && acceptTypes.length ? acceptTypes : ['file']
			return values.filter(item => ['image', 'file', 'video'].indexOf(item) >= 0)
		},
		parseFileLibraryExtensions(text) {
			if (!text) {
				return []
			}
			return String(text).split(/[\s,，、\n]+/)
				.map(item => item.trim().toLowerCase())
				.filter(item => item)
				.map(item => item.indexOf('.') === 0 ? item : `.${item}`)
		},
		onFileLibraryAllowLibraryChange(event) {
			this.fileLibraryForm.allowLibrary = !!(event && event.detail && event.detail.value)
		},
		onFileLibraryCropImagesChange(event) {
			this.fileLibraryForm.cropImages = !!(event && event.detail && event.detail.value)
		},
		onImageUploadCropImagesChange(event) {
			const checked = !!(event && event.detail && event.detail.value)
			if (this.isMultiImage) {
				this.multiImageForm.cropImages = checked
				return
			}
			this.imageUploadForm.cropImages = checked
		},
		getCascadeLevelKey(level) {
			if (!level) {
				return ''
			}
			return typeof level.key === 'string' && !isBlankValue(level.key) ? level.key : level.table || ''
		},
		getResolvedSelfTreeLabel() {
			return this.cascadeForm.selfTree.label || this.resolvedFieldTitle || ''
		},
		getCascadeLevelLabel(parsedDefinition, level) {
			if (!parsedDefinition || !level) {
				return ''
			}
			const levelKey = this.getCascadeLevelKey(level)
			if (!levelKey) {
				return ''
			}
			const labels = parsedDefinition.labels || {}
			// 旧明细按表名保存标题，顺序等其它配置改动时仍应保留它。
			const label = labels[levelKey]
			if (typeof label === 'string' && !isBlankValue(label)) return label
			const legacyLabel = labels[level.table]
			return typeof legacyLabel === 'string' && !isBlankValue(legacyLabel) ? legacyLabel : ''
		},
		emitEntity(controlDetail) {
			const entity = this.entity && typeof this.entity === 'object' ? this.entity : {}
			if (entity.controlDetail === controlDetail) {
				return
			}
			// Vue3响应式对象支持直接赋值，沿用原实体与receive事件。
			entity.controlDetail = controlDetail
			this.$emit('receive', entity)
		},
		addLevel() {
			this.cascadeForm.levels.push(createEmptyLevel())
		},
		removeLevel(index) {
			this.cascadeForm.levels.splice(index, 1)
			if (!this.cascadeForm.levels.length) {
				this.cascadeForm.levels.push(createEmptyLevel())
			}
		},
		moveLevel(index, offset) {
			const targetIndex = index + offset
			if (targetIndex < 0 || targetIndex >= this.cascadeForm.levels.length) {
				return
			}
			const levels = this.cascadeForm.levels.slice()
			const temp = levels[index]
			levels[index] = levels[targetIndex]
			levels[targetIndex] = temp
			this.cascadeForm.levels = levels
		},
		onSourceModeChange(event) {
			const value = event && event.detail ? event.detail.value : ''
			this.cascadeForm.sourceMode = value || SOURCE_MODE_CROSS_TABLE
		}
	}
}
</script>

<style scoped>
.control-detail-editor {
	padding: 20rpx;
	border: 1px solid #e5eef8;
	border-radius: 20rpx;
	background: linear-gradient(180deg, #f9fbff 0%, #f3f8ff 100%);
}

.cascade-editor,
.plain-editor {
	display: flex;
	flex-direction: column;
	gap: 20rpx;
}

.editor-header,
.level-card-header {
	display: flex;
	align-items: flex-start;
	justify-content: space-between;
	gap: 20rpx;
}

.editor-title {
	display: block;
	font-size: 30rpx;
	font-weight: 600;
	color: #1f2a44;
}

.editor-desc {
	display: block;
	margin-top: 8rpx;
	font-size: 24rpx;
	line-height: 1.6;
	color: #6b7280;
}

.plain-desc {
	margin-top: 0;
}

.editor-row {
	display: flex;
	flex-direction: column;
	gap: 10rpx;
}

.editor-static-text {
	min-height: 72rpx;
	padding: 20rpx 24rpx;
	border: 1px dashed #c9d7ea;
	border-radius: 16rpx;
	background: rgba(255, 255, 255, 0.78);
	font-size: 26rpx;
	line-height: 1.6;
	color: #475569;
	box-sizing: border-box;
}

.editor-static-inline {
	font-size: 24rpx;
	color: #475569;
}

.switch-row {
	min-height: 72rpx;
	display: flex;
	align-items: center;
	gap: 16rpx;
	padding: 0 6rpx;
}

.editor-label {
	font-size: 24rpx;
	color: #4b5563;
}

.editor-empty {
	padding: 24rpx;
	border-radius: 16rpx;
	background: #ffffff;
	font-size: 24rpx;
	color: #6b7280;
}

.source-mode-radio-group {
	display: flex;
	flex-wrap: wrap;
	gap: 16rpx 24rpx;
	padding: 20rpx 24rpx;
	border: 1px solid #dbe5f1;
	border-radius: 16rpx;
	background: #ffffff;
}

.source-mode-radio-item {
	display: inline-flex;
	align-items: center;
	gap: 6rpx;
	font-size: 0;
}

.source-mode-radio-item radio {
	transform: scale(0.82);
	transform-origin: center;
}

.source-mode-radio-text {
	font-size: 24rpx;
	color: #1f2937;
}

.level-card {
	padding: 20rpx;
	border-radius: 18rpx;
	background: #ffffff;
	box-shadow: 0 8rpx 20rpx rgba(15, 23, 42, 0.05);
}

.level-card-title {
	font-size: 28rpx;
	font-weight: 600;
	color: #1f2937;
}

.level-card-actions {
	display: flex;
	gap: 12rpx;
	flex-wrap: wrap;
	justify-content: flex-end;
}

.level-grid {
	margin-top: 20rpx;
	display: grid;
	grid-template-columns: repeat(2, minmax(0, 1fr));
	gap: 18rpx;
}

.editor-preview {
	padding: 20rpx;
	border-radius: 18rpx;
	background: #111827;
}

.editor-preview .editor-label {
	color: #cbd5e1;
}

.editor-preview-text {
	display: block;
	margin-top: 12rpx;
	font-size: 24rpx;
	line-height: 1.7;
	word-break: break-all;
	color: #f9fafb;
}

.editor-tip {
	display: block;
	margin-top: 20rpx;
	font-size: 22rpx;
	line-height: 1.7;
	color: #64748b;
}

.editor-tip-inline {
	display: block;
	font-size: 22rpx;
	line-height: 1.6;
	color: #64748b;
}

@media screen and (max-width: 768px) {
	.level-grid {
		grid-template-columns: 1fr;
	}

	.editor-header,
	.level-card-header {
		flex-direction: column;
	}

	.level-card-actions {
		justify-content: flex-start;
	}
}
</style>
