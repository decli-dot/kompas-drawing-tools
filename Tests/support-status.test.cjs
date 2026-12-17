const fs = require("node:fs");
const vm = require("node:vm");
const crypto = require("node:crypto");
const assert = require("node:assert/strict");
const source = fs.readFileSync(__dirname + "/../Tools/SupportStatus/Code.gs", "utf8");
const key = crypto.randomBytes(32).toString("hex");
const digest = text => crypto.createHash("sha256").update(text).digest();
const hash = digest(key).toString("hex");
const header = ["Статус", "Релиз", "Ответ пользователю"];
const data = [[["Номер"], ["KDT-0001"], ["KDT-0002"]],
    [header, ["Выпущено", "1.1.0", "Готово"], ["Нужны данные", "", "Чужой ответ"]],
    [["Хеш ключа"], [hash], ["a".repeat(64)]]];
let reads = 0;
const env = {ContentService: {MimeType: {JSON:"json"}, createTextOutput: s=>({setMimeType:()=>JSON.parse(s)})},
    Utilities: {DigestAlgorithm:{},Charset:{},computeDigest:(_,s)=>Array.from(new Int8Array(digest(s)))},
    Sheets: {Spreadsheets: {Values: {batchGet: (_,args) => {
        assert.deepEqual(Array.from(args.ranges),["'Обращения'!A1:A","'Обращения'!E1:G","'Обращения'!K1:K"]);
        reads++;
        return {valueRanges:data.map(values=>({values}))};
    }}}}};
vm.runInNewContext(source, env);
const post=keys=>env.doPost({postData:{contents:JSON.stringify({keys})}});
for (const input of [undefined, [], ["KDT-0001"], [key.toUpperCase()], Array(21).fill(key)])
    assert.equal(post(input).ok,false);
assert.equal(reads,0);
assert.deepEqual(post([hash]),{ok:true,items:[]});
assert.deepEqual(post([key]),{ok:true,items:[{hash,number:'KDT-0001',state:'Выпущено',answer:'Готово',version:'1.1.0'}]});
data[1][1][0]="Исправлено";
assert.equal(post([key]).items[0].version,"");
data[1][1][2]="=H2";
assert.equal(post([key]).ok,false);
data[1][1][2]="Готово";
data[2][2][0]=hash;
assert.equal(post([key]).ok,false);
data[2][2][0]="";
data[1][0][2]="Внутренняя заметка";
assert.equal(post([key]).ok,false);
console.log("PASS: status service projection, keys, duplicates, schema and release validation.");
