// Vérifie les traductions de lang\<code>.txt par rapport aux textes du code (L.T, L.Count et la table de Lang.cs).
//   node tools/lang.js          liste ce qui manque, ce qui est en trop, et les {0} oubliés (code de sortie 1 s'il y en a)
//   node tools/lang.js --list   écrit tous les textes : anglais<TAB>français
// Un texte au pluriel a pour clé "singulier|pluriel", et autant de formes que la langue en demande, séparées par "|".
const fs = require('fs'), path = require('path');
const root = path.join(__dirname, '..'), app = path.join(root, 'app');
const S = '"((?:[^"\\\\]|\\\\.)*)"', un = s => s.replace(/\\(["\\])/g, '$1');
const texts = new Map();
const add = (en, fr, where) => { en = un(en); fr = un(fr); if (!texts.has(en)) texts.set(en, { fr: new Set(), where }); texts.get(en).fr.add(fr); };
for (const f of fs.readdirSync(app).filter(f => f.endsWith('.cs'))) {
  const s = fs.readFileSync(path.join(app, f), 'utf8');
  for (const m of s.matchAll(new RegExp('L\\.T\\(\\s*' + S + '\\s*,\\s*' + S + '\\s*\\)', 'g'))) add(m[1], m[2], f);
  if (f === 'Lang.cs') { for (const m of s.matchAll(new RegExp('(?<![\\w.])T\\(' + S + ', ' + S + '\\)', 'g'))) add(m[1], m[2], f); for (const m of s.matchAll(new RegExp('new\\[\\]\\{' + S + ', ' + S + '\\}\\}', 'g'))) add(m[1], m[2], f); }
  for (const m of s.matchAll(new RegExp('L\\.Count\\([^"]*?' + [S, S, S, S].join('\\s*,\\s*'), 'g'))) add(m[1] + '|' + m[2], m[3] + '|' + m[4], f);
  const calls = (s.match(/L\.T\(/g) || []).length, seen = [...s.matchAll(new RegExp('L\\.T\\(\\s*' + S + '\\s*,\\s*' + S + '\\s*\\)', 'g'))].length;
  if (calls !== seen) { console.log(f + ' : ' + (calls - seen) + ' appel(s) L.T illisibles'); process.exitCode = 1; }
}
if (process.argv[2] === '--list') { for (const [en, t] of texts) console.log(en + '\t' + [...t.fr].join('  ///  ')); return; }
const holes = s => (s.match(/\{\d[^}]*\}/g) || []).sort().join(), forms = { ru: 3, pl: 3, tr: 2, ko: 1, 'zh-Hans': 1, 'zh-Hant': 1 };
for (const f of fs.readdirSync(path.join(root, 'lang'))) {
  const code = path.basename(f, '.txt'), got = new Map(), bad = [];
  for (const line of fs.readFileSync(path.join(root, 'lang', f), 'utf8').replace(/^\ufeff/, '').split(/\r?\n/)) { if (!line) continue; const t = line.indexOf('\t'); if (t < 1) { bad.push('ligne sans tabulation : ' + line); continue; } if (got.has(line.slice(0, t))) bad.push('en double : ' + line.slice(0, t)); got.set(line.slice(0, t), line.slice(t + 1)); }
  for (const [en] of texts) {
    const v = got.get(en);
    if (!v) { bad.push('manque : ' + en); continue; }
    if (holes(en) !== holes(v)) bad.push('{} différents : ' + en + ' => ' + v);
    if (/^ | $/.test(en) && (/^ /.test(en) !== /^ /.test(v) && !/^zh|ko/.test(code) || / $/.test(en) !== / $/.test(v) && !/^zh/.test(code))) bad.push('espace au bord : ' + en + ' => ' + v);
    if (en.includes('|') && v.split('|').length !== (forms[code] || 2)) bad.push('nombre de formes : ' + en + ' => ' + v);
  }
  for (const k of got.keys()) if (!texts.has(k)) bad.push('en trop : ' + k);
  console.log(code + ' : ' + got.size + ' textes, ' + bad.length + ' problème(s)' + bad.slice(0, 40).map(b => '\n  ' + b).join(''));
  if (bad.length) process.exitCode = 1;
}
