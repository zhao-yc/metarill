/** 读取 SheetJS 已解包的 OOXML 部件，使用浏览器的 XML 解析器处理命名空间与字符实体。 */
function readXmlPart(files, path) {
	const content = files[path]?.content;
	if (!content) throw new Error('工作簿缺少必要部件：' + path);
	const bytes = content instanceof Uint8Array ? content : new Uint8Array(content);
	const encoding = bytes[0] === 255 && bytes[1] === 254 ? 'utf-16le'
		: bytes[0] === 254 && bytes[1] === 255 ? 'utf-16be' : 'utf-8';
	const xml = new TextDecoder(encoding).decode(bytes);
	if (xml.includes('<!DOCTYPE')) throw new Error('工作簿 XML 格式无效：' + path);
	const document = new DOMParser().parseFromString(xml, 'application/xml');
	if (document.getElementsByTagName('parsererror').length)
		throw new Error('工作簿 XML 格式无效：' + path);
	return document;
}

/** 首表的物理文件由工作簿关系决定，不能假定 sheet1.xml 就是导入表。 */
function firstWorksheetPart(workbook) {
	const path = workbook.Directory.workbooks[0].replace(/^\/+/, '');
	const slash = path.lastIndexOf('/') + 1;
	const relationships = path.slice(0, slash) + '_rels/' + path.slice(slash) + '.rels';
	const document = readXmlPart(workbook.files, relationships);
	const id = workbook.Workbook?.Sheets?.[0]?.id;
	const relation = Array.from(document.getElementsByTagNameNS('*', 'Relationship'))
		.find(item => item.getAttribute('Id') === id);
	const target = relation?.getAttribute('Target');
	if (!target || relation.getAttribute('TargetMode') === 'External') throw new Error('工作簿首表关系无效。');
	const url = new URL(target, 'https://workbook.invalid/' + path);
	if (url.origin !== 'https://workbook.invalid' || url.search || url.hash) throw new Error('工作簿首表路径无效。');
	return decodeURIComponent(url.pathname.slice(1));
}

/** 仅为标准导入的已发布小数列恢复原始字面值。XLS 的数字在文件中已是二进制浮点。 */
export function spreadsheetDecimalCells(xlsx, workbook, binary, isCsv, columns) {
	if (columns.size === 0) return () => undefined;
	if (isCsv) {
		const raw = xlsx.read(binary, { type: 'binary', raw: true, sheets: 0 });
		const sheet = raw.Sheets[raw.SheetNames[0]];
		return address => sheet?.[address]?.v;
	}
	if (!workbook.files || !workbook.Directory?.workbooks?.[0]?.endsWith('.xml')) return () => undefined;
	const document = readXmlPart(workbook.files, firstWorksheetPart(workbook));
	const data = document.getElementsByTagNameNS('*', 'sheetData')[0];
	const values = new Map();
	let row = -1;
	for (const element of data?.children ?? []) {
		if (element.localName !== 'row') continue;
		const number = element.getAttribute('r');
		row = number === null ? row + 1 : Number(number) - 1;
		let column = -1;
		for (const cell of element.children) {
			if (cell.localName !== 'c') continue;
			const id = cell.getAttribute('r');
			column = id === null ? column + 1 : xlsx.utils.decode_cell(id).c;
			if (!columns.has(column) || (cell.hasAttribute('t') && cell.getAttribute('t') !== 'n')) continue;
			const value = Array.from(cell.children).find(child => child.localName === 'v');
			if (value) values.set(id ?? xlsx.utils.encode_cell({ r: row, c: column }), value.textContent);
		}
	}
	return address => values.get(address);
}
