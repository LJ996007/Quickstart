// Test-only dependency installed under artifacts/debug/checks/office-preview/fixture-tools.
const fs = require('node:fs');
const path = require('node:path');
const root = path.resolve(__dirname, '../artifacts/debug/checks/office-preview');
const xlsx = require(path.join(root, 'fixture-tools/node_modules/xlsx'));
const book = xlsx.utils.book_new();
const sheet = xlsx.utils.aoa_to_sheet([
  ['项目名称', '数量', '含税金额'], ['中文测试', 0, 1234.50], ['合同条款', 2, 2469], ['复制内容', false, '保留中文与零值']
]);
sheet['!cols'] = [{ wch: 24 }, { wch: 16 }, { wch: 28 }];
sheet.C2.z = '#,##0.00';
sheet.C3.f = 'C2*B3';
xlsx.utils.book_append_sheet(book, sheet, '采购清单');
xlsx.utils.book_append_sheet(book, xlsx.utils.aoa_to_sheet([['第二工作表'], ['切换复制成功']]), '第二页');
for (let i = 3; i <= 20; i++) {
  xlsx.utils.book_append_sheet(book, xlsx.utils.aoa_to_sheet([[`核验数据 ${i}`]]), `第 ${i} 页采购记录`);
}
xlsx.writeFile(book, path.join(root, '预览 测试.xls'));
// The SheetJS community writer omits formulas in BIFF8. Exercise cached formulas in OOXML.
xlsx.utils.sheet_add_aoa(sheet, [
  ['报价得分', 27.801724137931, 27.9826464208243],
  ['百分比和千分位', 0.27801724137931, 2469.5],
  ['零值和日期', 0, 46000],
  ['逻辑和文本', false, '=A1'],
  ['公式错误', 7]
], { origin: 'A5' });
for (const [address, formula, format] of [
  ['B5', '27.801724137931', '0.00'], ['C5', '27.9826464208243', '0.00'],
  ['B6', 'B5/100', '0.0%'], ['C6', '2469.5', '#,##0.00'],
  ['B7', '0', '0.00;(0.00);"-"'], ['C7', '46000', 'yyyy-mm-dd'],
  ['B8', 'FALSE()', 'General'], ['C8', '"=A1"', 'General'], ['B9', '1/0', 'yyyy-mm-dd']
]) {
  sheet[address].f = formula;
  sheet[address].z = format;
}
sheet.B9.t = 'e';
xlsx.writeFile(book, path.join(root, '预览 测试.xlsx'));
// Supply a sample VBA project to exercise a workbook containing real macros.
if (process.env.QUICKSTART_TEST_VBA_PROJECT) book.vbaraw = fs.readFileSync(process.env.QUICKSTART_TEST_VBA_PROJECT);
xlsx.writeFile(book, path.join(root, '预览 测试.xlsm'));
const resized = xlsx.utils.book_new();
const resizedRows = Array.from({ length: 40 }, (_, row) =>
  Array.from({ length: 8 }, (_, col) => row === 0 ? `列 ${col + 1}` : `R${row + 1}C${col + 1}`));
const resizedSheet = xlsx.utils.aoa_to_sheet(resizedRows);
resizedSheet['!cols'] = Array.from({ length: 8 }, (_, col) => ({ wch: col === 2 ? 24 : 16 }));
xlsx.utils.book_append_sheet(resized, resizedSheet, '缩放测试');
xlsx.writeFile(resized, path.join(root, '缩放 测试.xlsx'));
const large = xlsx.utils.book_new();
const rows = Array.from({length: 10000}, (_, i) => [`第 ${i + 1} 行`, i, i * 1.5]);
xlsx.utils.book_append_sheet(large, xlsx.utils.aoa_to_sheet(rows), '一万行');
xlsx.writeFile(large, path.join(root, '万行表格.xlsx'));
console.log('Created XLSX, XLSM, BIFF8 XLS, and 10,000-row workbook fixtures.');
