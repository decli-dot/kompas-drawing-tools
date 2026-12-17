// Read-only web app. Substitute the private workbook ID in the deployment copy only.
const TRACKER_ID = 'REPLACE_WITH_SPREADSHEET_ID';
const STATES = ['Получено', 'Нужны данные', 'В работе', 'Исправлено', 'Выпущено'];

function doPost(e) {
  const respond = data => ContentService.createTextOutput(JSON.stringify(data))
    .setMimeType(ContentService.MimeType.JSON);
  try {
    const body = e && e.postData && e.postData.contents;
    if (!body || body.length > 2048) return respond({ok:false});
    const keys = JSON.parse(body).keys;
    if (!Array.isArray(keys) || !keys.length || keys.length > 20 ||
        keys.some(k => typeof k !== 'string' || !/^[a-f0-9]{64}$/.test(k))) return respond({ok:false});
    const hashes = keys.map(key => Utilities.computeDigest(Utilities.DigestAlgorithm.SHA_256, key,
      Utilities.Charset.UTF_8).map(b => ('0' + (b & 255).toString(16)).slice(-2)).join(''));
    // One snapshot, only the columns needed. Never take a spreadsheet ID, query or range from a client.
    const data = Sheets.Spreadsheets.Values.batchGet(TRACKER_ID, {
      ranges: ["'Обращения'!A1:A", "'Обращения'!E1:G", "'Обращения'!K1:K"],
      valueRenderOption: 'FORMULA'
    }).valueRanges;
    return respond({ok:true, items:lookup_(hashes, data.map(range => range.values))});
  } catch (_) {
    return respond({ok:false});
  }
}

function lookup_(hashes, columns) {
  const [numbers, fields, digests] = columns;
  if (numbers[0][0] !== 'Номер' || fields[0].join('|') !== 'Статус|Релиз|Ответ пользователю' ||
      digests[0][0] !== 'Хеш ключа') throw Error('Schema');
  const wanted = new Set(hashes), items = new Map(), seen = new Set();
  for (let i = 1; i < digests.length; i++) {
    const digest = digests[i][0];
    if (!wanted.has(digest)) continue;
    if (seen.has(digest)) throw Error('Duplicate');
    seen.add(digest);
    const number = numbers[i][0];
    const [state, version = '', answer = ''] = fields[i];
    if (!/^KDT-[0-9]{4,9}$/.test(number) || !STATES.includes(state) ||
        typeof answer !== 'string' || answer.length > 2000 || /^\s*=/.test(answer) ||
        (state === 'Выпущено' && !/^\d{1,4}\.\d{1,4}\.\d{1,4}$/.test(version))) throw Error('Row');
    items.set(digest, {hash:digest, number, state, answer, version:state === 'Выпущено' ? version : ''});
  }
  return Array.from(items.values());
}
