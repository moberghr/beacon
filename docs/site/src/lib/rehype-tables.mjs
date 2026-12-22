// Markdown tables in the rendered pages (the .md and llms*.txt outputs come from the source and never see this):
//
// - every table is wrapped in <div class="bx-table">, the frame that scrolls a table too wide for the column, so a
//   wide table never spills over the "On this page" list;
// - inline code in a cell may break after . : / _ , and between camelCase words (<wbr>), so a key such as
//   Beacon:UserManagement:MinimumPasswordLength wraps at its segments instead of widening the table;
// - on a page whose frontmatter says `hub: true`, a link table (every row has exactly one cell that is nothing but
//   one link, in the same column) becomes a list of cards: the first cell is the title, the link is the target.

/** @typedef {{ type: string, tagName?: string, value?: string, properties?: Record<string, unknown>, children?: Node[] }} Node */

/** @param {string} tagName @param {Record<string, unknown>} properties @param {Node[]} children @returns {Node} */
const el = (tagName, properties, children) => ({ type: 'element', tagName, properties, children });

/** @param {Node} node */
const isBlank = (node) => node.type === 'text' && !(node.value ?? '').trim();

/** @param {Node} node @param {string} tagName @returns {Node[]} */
const childrenNamed = (node, tagName) => (node.children ?? []).filter((child) => child.tagName === tagName);

/** The body rows of a table, with or without a <tbody>. @param {Node} table */
function bodyRows(table) {
	const bodies = childrenNamed(table, 'tbody');
	return bodies.length > 0 ? bodies.flatMap((body) => childrenNamed(body, 'tr')) : childrenNamed(table, 'tr');
}

/** The cell's single link when the cell holds nothing else. @param {Node} cell */
function soleLink(cell) {
	const content = (cell.children ?? []).filter((child) => !isBlank(child));
	return content.length === 1 && content[0].tagName === 'a' ? content[0] : undefined;
}

/** The column of the link cell when every row has exactly one, in the same column; else -1. @param {Node} table */
function linkColumn(table) {
	const rows = bodyRows(table);
	let column = -1;
	for (const row of rows) {
		const cells = childrenNamed(row, 'td');
		const linkCells = cells.flatMap((cell, index) => (soleLink(cell) ? [index] : []));
		if (linkCells.length !== 1 || (column !== -1 && column !== linkCells[0])) {
			return -1;
		}
		column = linkCells[0];
	}
	return rows.length > 0 ? column : -1;
}

/** @param {Node} table @param {number} column @returns {Node} */
function toCards(table, column) {
	const cards = bodyRows(table).map((row) => {
		const cells = childrenNamed(row, 'td');
		const link = /** @type {Node} */ (soleLink(cells[column]));
		link.properties = { ...link.properties, className: ['bx-card__link'] };
		const last = cells.length - 1;
		const metaColumn = cells.length >= 3 && last !== column ? last : -1;
		const parts = [el('p', { className: ['bx-card__title'] }, cells[0].children ?? [])];
		cells.forEach((cell, index) => {
			if (index !== 0 && index !== column && index !== metaColumn) {
				parts.push(el('p', { className: ['bx-card__text'] }, cell.children ?? []));
			}
		});
		if (column !== 0) {
			parts.push(el('p', { className: ['bx-card__action'] }, [link]));
		}
		if (metaColumn !== -1) {
			parts.push(el('p', { className: ['bx-card__meta'] }, cells[metaColumn].children ?? []));
		}
		return el('li', { className: ['bx-card'] }, parts);
	});
	return el('ul', { className: ['bx-cards'], role: 'list' }, cards);
}

const BREAK_AFTER = /(?<=[.:/_,])(?=[^.:/_,])|(?<=[a-z0-9])(?=[A-Z])/;

/** Inserts <wbr> into the text of inline code below a table cell. @param {Node} node @param {boolean} inCode */
function addBreaks(node, inCode = false) {
	if (!node.children) {
		return;
	}
	const code = inCode || node.tagName === 'code';
	node.children = node.children.flatMap((child) => {
		if (!code || child.type !== 'text') {
			addBreaks(child, code);
			return [child];
		}
		const pieces = (child.value ?? '').split(BREAK_AFTER);
		return pieces.flatMap((value, index) => (index === 0 ? [{ type: 'text', value }] : [el('wbr', {}, []), { type: 'text', value }]));
	});
}

/** Whether the first column only numbers the rows, so it needs no room for a name. @param {Node} table */
function isNumbered(table) {
	const head = childrenNamed(table, 'thead').flatMap((group) => childrenNamed(group, 'tr'))[0];
	return head?.children?.find((cell) => cell.tagName === 'th')?.children?.[0]?.value === '#';
}

export function rehypeTables() {
	return (/** @type {Node} */ tree, /** @type {{ data?: { astro?: { frontmatter?: Record<string, unknown> } } }} */ file) => {
		const hub = file.data?.astro?.frontmatter?.hub === true;

		/** @param {Node} parent */
		const walk = (parent) => {
			if (!parent.children) {
				return;
			}
			parent.children = parent.children.map((child) => {
				if (child.tagName !== 'table') {
					walk(child);
					return child;
				}
				const column = hub ? linkColumn(child) : -1;
				if (column !== -1) {
					return toCards(child, column);
				}
				for (const cell of [...childrenNamed(child, 'thead'), ...childrenNamed(child, 'tbody')].flatMap((group) => childrenNamed(group, 'tr'))) {
					addBreaks(cell);
				}
				return el('div', { className: isNumbered(child) ? ['bx-table', 'bx-table--numbered'] : ['bx-table'] }, [child]);
			});
		};
		walk(tree);
	};
}
