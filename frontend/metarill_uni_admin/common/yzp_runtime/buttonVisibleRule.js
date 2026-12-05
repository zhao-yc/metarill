import utils from '../utils'

const LOGIC_OPTIONS = [{
	value: 'AND',
	text: '且'
}, {
	value: 'OR',
	text: '或'
}]

const OPERATOR_OPTIONS = [{
	value: 'eq',
	text: '等于'
}, {
	value: 'ne',
	text: '不等于'
}, {
	value: 'in',
	text: '包含于'
}, {
	value: 'notIn',
	text: '不包含于'
}, {
	value: 'gt',
	text: '大于'
}, {
	value: 'gte',
	text: '大于等于'
}, {
	value: 'lt',
	text: '小于'
}, {
	value: 'lte',
	text: '小于等于'
}, {
	value: 'isBlank',
	text: '为空'
}, {
	value: 'isNotBlank',
	text: '不为空'
}]

function createEmptyCondition() {
	return {
		field: '',
		operator: 'eq',
		value: '',
		valueList: []
	}
}

function createEmptyRule() {
	return {
		logic: 'AND',
		conditions: []
	}
}

// 仅引用 JSON 值位置的数字词元，使规则和表单 JSON 内的数字都不先舍入。
const jsonNumberToken = /"(?:[^"\\]|\\[\s\S])*"|([:\[,]\s*)(-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)(?=\s*[,}\]])/g

function parseJsonWithExactNumbers(text) {
	return JSON.parse(text.replace(jsonNumberToken, (token, separator, number) =>
		separator === undefined ? token : separator + JSON.stringify(number)))
}

function normalizeRule(ruleLike) {
	if (utils.isBlank(ruleLike)) {
		return createEmptyRule()
	}
	let rule = ruleLike
	if (typeof ruleLike === 'string') {
		try {
			rule = parseJsonWithExactNumbers(ruleLike)
		} catch (error) {
			return createEmptyRule()
		}
	}
	if (!rule || typeof rule !== 'object') {
		return createEmptyRule()
	}
	return {
		logic: normalizeLogic(rule.logic),
		conditions: normalizeConditions(rule.conditions),
		groups: normalizeGroups(rule.groups)
	}
}

function normalizeLogic(logic) {
	return String(logic || 'AND').toUpperCase() === 'OR' ? 'OR' : 'AND'
}

function normalizeConditions(conditions) {
	if (!Array.isArray(conditions)) {
		return []
	}
	return conditions.map((condition) => {
		const current = condition || {}
		const operator = current.operator || 'eq'
		return {
			field: current.field || '',
			operator,
			value: current.value == null ? '' : String(current.value),
			valueList: normalizeValueList(current.valueList, current.value)
		}
	})
}

function normalizeGroups(groups) {
	if (!Array.isArray(groups)) {
		return []
	}
	return groups.map((group) => normalizeRule(group))
}

function normalizeValueList(valueList, singleValue) {
	const explicitValues = Array.isArray(valueList) ? valueList : singleValue
	if (Array.isArray(explicitValues)) {
		// 显式数组的空项仍是候选。逗号或换行产生的空片段才按原规则忽略。
		return explicitValues.map((item) => item == null ? '' : String(item))
	}
	if (isBlankValue(singleValue)) {
		return []
	}
	return String(singleValue)
		.split(/[\n,]/)
		.filter((item) => !isBlankValue(item))
		.map(trimRuleText)
}

function serializeRule(ruleLike) {
	const rule = normalizeRule(ruleLike)
	if (!rule.conditions.length && !(rule.groups && rule.groups.length)) {
		return ''
	}
	return JSON.stringify(rule)
}

// 原编辑器只编辑首层。已有候选边界及分组保留为 JSON，避免仅修改一行时重写其它条件。
function readEditorRule(ruleLike) {
	let source, exact
	try {
		const text = typeof ruleLike === 'string' ? ruleLike : JSON.stringify(ruleLike)
		source = JSON.parse(text)
		if (!source || typeof source !== 'object' || Array.isArray(source)) return createEmptyRule()
		exact = parseJsonWithExactNumbers(text)
	} catch {
		return createEmptyRule()
	}
	return {
		logic: normalizeLogic(source.logic),
		groupsJson: Array.isArray(source.groups) ? stringifyExactJson(source.groups, exact.groups) : '[]',
		conditions: normalizeConditions(exact.conditions).map((condition, index) => {
			const raw = source.conditions[index]
			const original = exact.conditions[index]
			const value = usesCandidateList(condition.operator) ? condition.valueList.join('\n') : condition.value
			const draft = { field: condition.field, operator: condition.operator, value }
			const operands = ['value', 'valueList']
				.filter((key) => raw && Object.prototype.hasOwnProperty.call(raw, key))
				.map((key) => JSON.stringify(key) + ':' + stringifyExactJson(raw[key], original[key]))
			return { ...draft, saved: { ...draft, json: stringifyExactJson(raw, original), operands } }
		})
	}
}

// 用原解析结果区分字符串和数字，用保留精度的解析结果写出数字，不经 JavaScript 舍入。
function stringifyExactJson(source, exact) {
	if (typeof source === 'number') return exact
	if (Array.isArray(source)) {
		return '[' + source.map((item, index) => stringifyExactJson(item, exact[index])).join(',') + ']'
	}
	if (source !== null && typeof source === 'object') {
		return '{' + Object.keys(source).map((key) =>
			JSON.stringify(key) + ':' + stringifyExactJson(source[key], exact[key])).join(',') + '}'
	}
	return JSON.stringify(source)
}

function usesCandidateList(operator) {
	return operator === 'in' || operator === 'notIn'
}

function serializeEditorRule(rule) {
	const groups = rule.groupsJson || '[]'
	const conditions = rule.conditions.map(serializeEditorCondition)
	if (!conditions.length && groups === '[]') return ''
	return '{"logic":' + JSON.stringify(normalizeLogic(rule.logic)) +
		',"conditions":[' + conditions.join(',') + '],"groups":' + groups + '}'
}

function serializeEditorCondition({ field, operator, value, saved }) {
	if (saved && saved.value === value) {
		if (saved.field === field && saved.operator === operator) return saved.json
		if (saved.operator === operator || usesCandidateList(saved.operator) && usesCandidateList(operator)) {
			const keys = ['"field":' + JSON.stringify(field), '"operator":' + JSON.stringify(operator)]
			return '{' + keys.concat(saved.operands).join(',') + '}'
		}
	}
	return JSON.stringify(normalizeConditions([{ field, operator, value }])[0])
}

const invalidBooleanOption = Symbol('invalidBooleanOption')

function evaluateRule(ruleLike, entity, jsonObjectFields = [], booleanOptionFields = {}, fieldAliases = {}, calendarFields = {}, constantDisplayFields, timeFields) {
	const rule = normalizeRule(ruleLike)
	if (!rule.conditions.length && !(rule.groups && rule.groups.length)) {
		return true
	}
	let record = entity || {}
	if (constantDisplayFields) {
		// 用当前表单选值重算规则中的标签，保留实体上的服务器回显和提交字段。
		const labels = Object.fromEntries(Object.entries(constantDisplayFields)
			.map(([name, definition]) => [name, constantDisplayValue(record, definition)]))
		record = { ...record, ...labels }
	}
	const temporalFields = timeFields ? { ...calendarFields, ...timeFields } : calendarFields
	return evaluateGroup(rule, record, jsonObjectFields, booleanOptionFields, fieldAliases, temporalFields)
}

/** 常量标签按发布的值类型匹配，长整数和十进制保持精确。 */
function constantDisplayValue(record, { field, type, choices }) {
	const raw = record[field]
	if (raw == null || raw === '' && type !== 'string?') return null
	if (type === 'string?') return choices.find(choice => choice.value === raw)?.text ?? raw
	if (type === 'bool?') {
		const value = readBooleanOption(record, raw)
		if (value === invalidBooleanOption) return value
		return choices.find(choice => choice.value === Number(value))?.text ?? (value ? 'True' : 'False')
	}
	const number = readRuleDecimal(trimRuleText(String(raw)))
	if (!number) return null
	if (type === 'double?') {
		const value = Number(raw)
		return Number.isFinite(value) ? choices.find(choice => choice.value === value)?.text ?? String(value) : null
	}
	return choices.find(choice => compareRuleDecimals(number, readRuleDecimal(String(choice.value))) === 0)?.text ?? String(raw)
}

/** 仅还原已声明的原布尔选项，表单和请求继续使用原数字。 */
function readBooleanOption(entity, value) {
	if (value === true || value === 1 || value === '1') return true
	if (value === false || value === 0 || value === '0') return false
	if (value == null || value === '') return null
	if (utils.isBlank(entity.id) && (value === 'true' || value === 'false')) return value === 'true'
	return invalidBooleanOption
}

function evaluateGroup(group, entity, jsonObjectFields, booleanOptionFields, fieldAliases, temporalFields) {
	const results = []
	;(group.conditions || []).forEach((condition) => {
		results.push(evaluateCondition(condition, entity, jsonObjectFields, booleanOptionFields, fieldAliases, temporalFields))
	})
	;(group.groups || []).forEach((childGroup) => {
		results.push(evaluateGroup(childGroup, entity, jsonObjectFields, booleanOptionFields, fieldAliases, temporalFields))
	})
	if (!results.length) {
		return true
	}
	if (group.logic === 'OR') {
		return results.some(Boolean)
	}
	return results.every(Boolean)
}

function evaluateCondition(condition, entity, jsonObjectFields, booleanOptionFields, fieldAliases, temporalFields) {
	const operator = condition.operator || 'eq'
	const actualValue = readFieldValue(entity, condition.field, jsonObjectFields, booleanOptionFields, fieldAliases)
	if (actualValue === invalidBooleanOption) return false
	const compare = expected => compareValues(actualValue, expected, temporalFields?.[condition.field])
	switch (operator) {
		case 'eq':
			return compare(condition.value) === 0
		case 'ne':
			return compare(condition.value) !== 0
		case 'gt':
			return compare(condition.value) > 0
		case 'gte':
			return compare(condition.value) >= 0
		case 'lt':
			return compare(condition.value) < 0
		case 'lte':
			return compare(condition.value) <= 0
		case 'in':
			return condition.valueList.some((item) => compare(item) === 0)
		case 'notIn':
			return !condition.valueList.some((item) => compare(item) === 0)
		case 'isBlank':
			return isBlankValue(actualValue)
		case 'isNotBlank':
			return !isBlankValue(actualValue)
		default:
			return false
	}
}

function readFieldValue(entity, field, jsonObjectFields, booleanOptionFields, fieldAliases) {
	if (!entity || isBlankValue(field)) {
		return null
	}
	if (booleanOptionFields && Object.prototype.hasOwnProperty.call(booleanOptionFields, field)) {
		return readBooleanOption(entity, entity[booleanOptionFields[field]])
	}
	const segments = String(field).split('.')
	// 别名由生成页面按已开放的字段声明，不能从实体内容反推字段。
	if (fieldAliases && Object.prototype.hasOwnProperty.call(fieldAliases, segments[0])) {
		segments[0] = fieldAliases[segments[0]]
	}
	if (segments.length > 1 && Array.isArray(jsonObjectFields) && jsonObjectFields.includes(segments[0])) {
		return readDeclaredJsonMember(entity[segments[0]], segments.slice(1))
	}
	return segments.reduce((current, segment) => {
		if (current == null || typeof current !== 'object') {
			return null
		}
		return current[segment]
	}, entity)
}

// 仅对生成器声明的 JSON 对象解析文本，精确保留标量数字。复合叶值仍沿用原比较输入。
function readDeclaredJsonMember(value, path) {
	if (typeof value !== 'string') return readObjectMember(value, path)
	try {
		const member = readObjectMember(parseJsonWithExactNumbers(value), path)
		return member !== null && typeof member === 'object' ? readObjectMember(JSON.parse(value), path) : member
	} catch {
		return null
	}
}

function readObjectMember(value, path, missing = null) {
	for (const [index, segment] of path.entries()) {
		// JSON 根必须是对象。已读到的子数组只开放末段长度，与 C# 规则使用同一语义。
		if (Array.isArray(value)) {
			return index > 0 && index === path.length - 1 && segment === 'length' ? value.length : missing
		}
		if (['__proto__', 'prototype', 'constructor'].includes(segment) ||
			!value || typeof value !== 'object' ||
			!Object.prototype.hasOwnProperty.call(value, segment)) {
			return missing
		}
		value = value[segment]
	}
	return value
}

function compareValues(actualValue, expectedValue, temporalType) {
	if (isBlankValue(actualValue) && isBlankValue(expectedValue)) {
		return 0
	}
	if (isBlankValue(actualValue)) {
		return -1
	}
	if (isBlankValue(expectedValue)) {
		return 1
	}
	const left = trimRuleText(String(actualValue))
	const right = trimRuleText(String(expectedValue))
	if (typeof temporalType === 'boolean') {
		const actual = calendarKey(left, temporalType)
		const expected = calendarKey(right, temporalType)
		if (actual && expected) return actual < expected ? -1 : actual > expected ? 1 : 0
	}
	if (temporalType === 'clock' || temporalType === 'duration') {
		const clock = temporalType === 'clock'
		const actual = timeKey(left, clock)
		const expected = timeKey(right, clock)
		if (actual && expected) return compareTimeKeys(actual, expected)
	}
	const actual = readRuleDecimal(left)
	const expected = readRuleDecimal(right)
	if (actual && expected) return compareRuleDecimals(actual, expected)
	// 原 Java 按 UTF-16 码元逐位比较，不能由浏览器地区设置合并不同文本。
	return left < right ? -1 : left > right ? 1 : 0
}

/** 无时区的日历值按有效年月日和六位小数秒比较，不经过浏览器 Date。 */
function calendarKey(text, dateOnly, precision = 6) {
	const match = /^(\d{4})-(\d{2})-(\d{2})(?:[T ](\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,7}))?)?$/.exec(text)
	if (!match || match[0].length !== text.length) return null
	const [, year, month, day, hour = '00', minute = '00', second = '00', fraction = ''] = match
	const leap = +year % 4 === 0 && (+year % 100 !== 0 || +year % 400 === 0)
	const days = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31][+month - 1]
	if (+year === 0 || !days || +day === 0 || +day > days || +hour > 23 || +minute > 59 || +second > 59 || fraction.length > precision) return null
	const date = year + '-' + month + '-' + day
	return dateOnly ? date : date + 'T' + hour + ':' + minute + ':' + second + '.' + fraction.padEnd(precision, '0')
}

/** 按原时间输入语法生成定宽比较键，保留有符号总小时和九位小数。 */
function timeKey(text, clock) {
	if (clock && text.length >= 19 && (text[10] === 'T' || text[10] === ' ')) {
		if (!calendarKey(text.slice(0, 10), true)) return null
		text = text.slice(11)
	}
	const match = /^(-?)([0-9]{2,6}):([0-9]{2})(?::([0-9]{2})(?:\.([0-9]{1,9}))?)?$/.exec(text)
	if (!match) return null
	const [, sign, hours, minute, second = '00', fraction = ''] = match
	if (clock && (sign || hours.length !== 2 || +hours > 23) || +minute > 59 || +second > 59) return null
	const magnitude = hours.padStart(6, '0') + minute + second + fraction.padEnd(9, '0')
	return { negative: sign === '-' && /[1-9]/.test(magnitude), magnitude }
}

/** 负时长按实际有符号顺序比较，定宽键保留小数精度。 */
function compareTimeKeys(left, right) {
	if (left.negative !== right.negative) return left.negative ? -1 : 1
	const order = left.magnitude < right.magnitude ? -1 : left.magnitude > right.magnitude ? 1 : 0
	return left.negative ? -order : order
}

function trimRuleText(text) {
	return text.replace(/^[\u0000-\u0020]+|[\u0000-\u0020]+$/g, '')
}

// 原判定按有效数字与数量级比较。指数只用来计算位数，不能展开成大量尾零。
function readRuleDecimal(text) {
	const match = /^([+-]?)([0-9]*)(?:\.([0-9]*))?(?:[eE]([+-]?[0-9]+))?$/.exec(text)
	if (!match) return null
	const [, sign, whole, fraction = '', exponentText = '0'] = match
	if (!whole.length && !fraction.length) return null
	const exponent = Number(exponentText)
	const scale = fraction.length - exponent
	if (!Number.isSafeInteger(exponent) || scale < -2147483648 || scale > 2147483647) return null
	const significant = (whole + fraction).replace(/^0+/, '')
	if (!significant) return { sign: 0, order: 0, digits: '' }
	return { sign: sign === '-' ? -1 : 1, order: significant.length - scale, digits: significant.replace(/0+$/, '') }
}

function compareRuleDecimals(left, right) {
	if (left.sign !== right.sign) return left.sign - right.sign
	if (!left.sign) return 0
	if (left.order !== right.order) return left.sign * (left.order - right.order)
	for (let index = 0; index < Math.max(left.digits.length, right.digits.length); index++) {
		const a = left.digits[index] || '0'
		const b = right.digits[index] || '0'
		if (a !== b) return left.sign * (a < b ? -1 : 1)
	}
	return 0
}

/** 保留字符串 ID 的精度，拒绝已被 JavaScript 舍入的整数回显。 */
function readOnlyInteger(value) {
	if (value === null || typeof value === 'number' && Number.isSafeInteger(value) ||
		typeof value === 'string' && (value === '' || /^-?[0-9]+(?:\.[0-9]+)?$/.test(value))) return value
	throw new Error('只读条件的整数值无效')
}

// 内部标记只为保留声明的数值类型，记录中的普通 JSON 对象不能冒充数值。
const exactReadOnlyNumber = Symbol()
const missingReadOnlyPath = Symbol()
const isReadOnlyNumber = value => typeof value === 'number' || Boolean(value?.[exactReadOnlyNumber])

/** 对照服务端的数值转换。数值文本接受 Java trim 和 BMP 的十进制数字。 */
function readReadOnlyNumber(value) {
	const exact = value?.[exactReadOnlyNumber]
	if (exact) return exact
	if (value === null || typeof value === 'boolean') value = value ? '1' : '0'
	if (typeof value !== 'string' && typeof value !== 'number') throw new Error('只读条件的数字字段无效')
	const text = trimRuleText(String(value))
	if (text.length > 65536) throw new Error('只读条件的数字字段无效')
	const ascii = text.replace(/\p{Nd}/gu, digit => {
		if (digit.length !== 1 || /^[0-9]$/.test(digit)) return digit
		const code = digit.charCodeAt(0)
		let start = code
		while (/\p{Nd}/u.test(String.fromCharCode(start - 1))) start--
		return String((code - start) % 10)
	})
	const parsed = readRuleDecimal(ascii || '0')
	if (!parsed) throw new Error('只读条件的数字字段无效')
	return parsed
}

function readOnlyNumberTruth(value) {
	if (value === missingReadOnlyPath) return false
	return value?.[exactReadOnlyNumber] ? value[exactReadOnlyNumber].sign !== 0 : Boolean(value)
}

/** 只读表达式中的精确数值保留类型。逻辑运算返回实际选中的操作数。 */
const readOnlyNumbers = {
	jsonPath(value, path, isNew) {
		let parsed = value
		if (typeof value === 'string') {
			try { parsed = JSON.parse(value) } catch { parsed = null }
		}
		const member = readObjectMember(parsed, path, missingReadOnlyPath)
		if (member === missingReadOnlyPath) return isNew ? missingReadOnlyPath : undefined
		if (typeof member !== 'number') return member
		// 先确定实际 JSON 类型，再从原文取数字词元。数字字符串仍是字符串，精度不依赖已解析的 Number。
		if (typeof value === 'string') return readOnlyNumbers.from(readObjectMember(parseJsonWithExactNumbers(value), path))
		if (!Number.isFinite(member) || Number.isInteger(member) && !Number.isSafeInteger(member))
			throw new Error('只读条件的 JSON 数字已经失去精度')
		return member
	},
	from(value, integer = false) {
		if (integer) value = readOnlyInteger(value)
		if (value === null) return null
		if (typeof value !== 'string' && typeof value !== 'number') throw new Error('只读条件的数字字段无效')
		return { [exactReadOnlyNumber]: readReadOnlyNumber(value) }
	},
	truth: readOnlyNumberTruth,
	choose(value, next, whenTruthy) {
		return readOnlyNumberTruth(value) === whenTruthy ? next() : value
	},
	compare(operation, left, right) {
		if (left === undefined || right === undefined) throw new Error('只读条件的字段缺失')
		const equality = ['==', '===', '!=', '!=='].includes(operation)
		if (left === missingReadOnlyPath || right === missingReadOnlyPath) {
			// 新增页未填写的 JSON 路径保持原 undefined 语义，已保存记录的缺失仍在上方拒绝。
			if (!equality) return false
			const equal = left === right || operation.length === 2 && (left === null || right === null)
			return operation.startsWith('!') ? !equal : equal
		}
		const compareNumbers = () => compareRuleDecimals(readReadOnlyNumber(left), readReadOnlyNumber(right))
		if (equality) {
			let equal
			if (left === null || right === null) equal = left === right
			else if (isReadOnlyNumber(left) && isReadOnlyNumber(right)) equal = compareNumbers() === 0
			else if (typeof left === typeof right && (typeof left === 'string' || typeof left === 'boolean')) equal = left === right
			else if (operation.length === 3) equal = false
			else if (isReadOnlyNumber(left) || isReadOnlyNumber(right) || typeof left === 'boolean' || typeof right === 'boolean')
				equal = compareNumbers() === 0
			else throw new Error('只读条件的字段类型无法比较')
			return operation.startsWith('!') ? !equal : equal
		}
		const comparison = typeof left === 'string' && typeof right === 'string'
			? (left === right ? 0 : left < right ? -1 : 1)
			: compareNumbers()
		return readOnlyOrder(operation, comparison)
	}
}

/** 将有序比较结果映射到受限只读表达式的运算符。 */
function readOnlyOrder(operation, comparison) {
	switch (operation) {
		case '==': case '===': return comparison === 0
		case '!=': case '!==': return comparison !== 0
		case '>': return comparison > 0
		case '>=': return comparison >= 0
		case '<': return comparison < 0
		case '<=': return comparison <= 0
		default: throw new Error('只读比较未发布')
	}
}

const typedReadOnlyTime = Symbol('typedReadOnlyTime')
const typedReadOnlyDate = Symbol('typedReadOnlyDate')

/** 日期取当天零点，日期时间保留原详情精度。固定宽度让两种字段都能按顺序比较。 */
function readOnlyCalendarKey(value, dateOnly) {
	if (typeof value !== 'string') return null
	if (!dateOnly) return calendarKey(value, false, 7)
	const day = calendarKey(value, true)
	return day && day + 'T00:00:00.0000000'
}

/** 带有显式偏移的 ISO 回显保留原文本语义，不能按无时区日期时间比较。 */
function hasReadOnlyCalendarOffset(value) {
	if (typeof value !== 'string' || value[10] !== 'T') return false
	const suffix = /(?:Z|[+-](?:(?:0[0-9]|1[0-3]):[0-5][0-9]|14:00))$/.exec(value)
	return suffix && suffix.index >= 19 && suffix.index + suffix[0].length === value.length &&
		calendarKey(value.slice(0, suffix.index), false, 7) !== null
}

/** 保留显式空值，并让详情现有只读守卫拦截无法解释的已存日期。 */
function readOnlyCalendarValue(value, dateOnly) {
	if (value === null || value === '') return value
	const key = readOnlyCalendarKey(value, dateOnly)
	if (!key && !dateOnly && hasReadOnlyCalendarOffset(value)) return value
	if (!key) throw new Error('只读条件的日期字段无效')
	return { [typedReadOnlyDate]: { value, dateOnly, key } }
}

/** 只读条件按类型保留日期、时间和精确数字，逻辑表达式仍返回实际选中的值。 */
const readOnlyValues = {
	...readOnlyNumbers,
	date(value) { return readOnlyCalendarValue(value, true) },
	dateTime(value) { return readOnlyCalendarValue(value, false) },
	time(value, clock) {
		if (value === null || value === '') return value
		const key = typeof value === 'string' ? timeKey(value, clock) : null
		if (!key) throw new Error('只读条件的时间字段无效')
		return { [typedReadOnlyTime]: { value, clock, key } }
	},
	compare(operation, left, right) {
		const leftDate = left?.[typedReadOnlyDate]
		const rightDate = right?.[typedReadOnlyDate]
		if (leftDate || rightDate) {
			const actual = leftDate?.key ?? readOnlyCalendarKey(left, rightDate.dateOnly)
			const expected = rightDate?.key ?? readOnlyCalendarKey(right, leftDate.dateOnly)
			if (actual && expected) return readOnlyOrder(operation, actual < expected ? -1 : actual > expected ? 1 : 0)
		}
		const leftTime = left?.[typedReadOnlyTime]
		const rightTime = right?.[typedReadOnlyTime]
		if (leftTime || rightTime) {
			const actual = leftTime?.key ?? (typeof left === 'string' ? timeKey(left, rightTime.clock) : null)
			const expected = rightTime?.key ?? (typeof right === 'string' ? timeKey(right, leftTime.clock) : null)
			if (actual && expected) return readOnlyOrder(operation, compareTimeKeys(actual, expected))
		}
		return readOnlyNumbers.compare(operation, leftDate?.value ?? leftTime?.value ?? left, rightDate?.value ?? rightTime?.value ?? right)
	}
}

/** 已生成的只读页面仍可使用原双数值接口。 */
function compareReadOnlyNumbers(operation, left, right) {
	return readOnlyNumbers.compare(operation, readOnlyNumbers.from(left), readOnlyNumbers.from(right))
}

/** 普通值沿用数字绑定，JSON 数字往返会丢位时改用等值的标准小数文本。 */
function decimalFormValue(value, asText = false) {
	if (typeof value !== 'string') return value
	const exact = readRuleDecimal(value)
	if (!exact || exact.order < -27 || exact.order > 29) return value
	if (!asText) {
		const numeric = Number(value)
		const encoded = readRuleDecimal(String(numeric))
		if (encoded && compareRuleDecimals(exact, encoded) === 0) return numeric
	}
	if (!exact.sign) return '0'
	const { digits, order, sign } = exact
	const magnitude = order <= 0 ? `0.${'0'.repeat(-order)}${digits}`
		: order >= digits.length ? digits.padEnd(order, '0') : `${digits.slice(0, order)}.${digits.slice(order)}`
	return (sign < 0 ? '-' : '') + magnitude
}

/** 只恢复已发布的顶层标量，嵌套字段和空值沿用默认解析。 */
function restoreDecimalFields(record, exact, fields) {
	if (!record || !exact) return
	for (const [field, asText] of fields) {
		const value = record[field]
		if (Object.prototype.hasOwnProperty.call(record, field) && (typeof value === 'number' || asText && typeof value === 'string'))
			record[field] = decimalFormValue(exact[field], asText)
	}
}

/** 原详情、分页及已选回读均保留原信封，只处理生成器已发布的数值位置。 */
function readDecimalResponse(text, { fields, shape, sums = [] }) {
	const response = JSON.parse(text)
	if (response?.code !== 200 || !response.data) return response
	const exact = parseJsonWithExactNumbers(text)
	const columns = Object.entries(fields)
	if (!shape) {
		if (!Array.isArray(response.data)) restoreDecimalFields(response.data, exact.data, columns)
		return response
	}
	const records = shape === 'page' ? response.data.records : response.data
	const exactRecords = shape === 'page' ? exact.data.records : exact.data
	if (Array.isArray(records)) {
		for (const [index, record] of records.entries()) restoreDecimalFields(record, exactRecords[index], columns)
	}
	const totalFields = [['currentPage', false], ['total', false]]
	for (const field of sums) {
		restoreDecimalFields(response.map?.statistics?.[field], exact.map?.statistics?.[field], totalFields)
	}
	return response
}

function isBlankValue(value) {
	if (value == null) {
		return true
	}
	if (typeof value === 'string') {
		// Java 的空白判断保留不换行空格，比对用的 trim 则另按 U+0020 边界执行。
		return /^[\u0009-\u000d\u001c-\u0020\u1680\u2000-\u2006\u2008-\u200a\u2028\u2029\u205f\u3000]*$/.test(value)
	}
	if (Array.isArray(value)) {
		return value.length === 0
	}
	return false
}

export {
	LOGIC_OPTIONS,
	OPERATOR_OPTIONS,
	createEmptyCondition,
	createEmptyRule,
	normalizeRule,
	serializeRule,
	readEditorRule,
	serializeEditorRule,
	evaluateRule,
	isBlankValue,
	parseJsonWithExactNumbers,
	readOnlyInteger,
	compareReadOnlyNumbers,
	readOnlyNumbers,
	readOnlyValues,
	decimalFormValue,
	readDecimalResponse
}
