import { readFile } from 'node:fs/promises';

// The pinned renderer embeds SheetJS's SSF engine (As), but its formula branch
// bypasses it. Reuse that engine without parsing the workbook a second time.
export const excelFormatPatch = {
  name: 'excel-format-patch',
  setup(build) {
    build.onLoad({ filter: /[\\/]@js-preview[\\/]excel[\\/]lib[\\/]index\.js$/ }, async ({ path }) => {
      let contents = await readFile(path, 'utf8');
      function replaceOnce(original, replacement) {
        const offset = contents.indexOf(original);
        if (offset < 0 || contents.indexOf(original, offset + original.length) >= 0) {
          throw new Error(`Recheck the Excel preview patch for this upstream version: ${original}`);
        }
        contents = contents.slice(0, offset) + replacement + contents.slice(offset + original.length);
      }

      replaceOnce('function As(e,t,r){', 'const quickstartFormatNumber = As;\nfunction As(e,t,r){');
      // ExcelJS's cell.value copy drops zero and false. Read the cached result getter.
      replaceOnce('case 6:return ci.get(r,"result.error")||r.result;',
        'case 6:return quickstartFormulaText(e, e.result, quickstartFormatNumber);');
      // SSF needs the original serial and the workbook's date system. A date
      // format can also be assigned to a formula that returns an error or text.
      replaceOnce('case a.ValueType.Formula:void 0!==e.result&&r&&n.isDateFmt(r.numFmt)&&(e.result=n.excelToDate(e.result,t.date1904)),"shared"===e.shareType',
        'case a.ValueType.Formula:"shared"===e.shareType');
      replaceOnce('pg(e,{type:"array"}),{bookType:"xlsx",type:"array"}',
        'pg(e,{type:"array",cellNF:!0}),{bookType:"xlsx",type:"array"}');
      // The grid receives finished text, including cached strings beginning with '='.
      replaceOnce('mode:"read",showToolbar:!1', 'mode:"read",evalPaused:!0,showToolbar:!1');
      return { contents: `${contents}\n${quickstartFormulaText.toString()}` };
    });
  }
};

function quickstartFormulaText(cell, result, format) {
  if (result == null) return '';
  if (typeof result === 'boolean') return result ? 'TRUE' : 'FALSE';
  if (typeof result === 'object' && 'error' in result) return result.error;

  try {
    return format(cell.numFmt || 'General', result, { date1904: cell.workbook.properties.date1904 });
  } catch {
    // Some custom format tokens are specific to Excel or the workbook's locale.
    return String(result);
  }
}
