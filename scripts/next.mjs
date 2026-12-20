import { readFileSync, existsSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { resolve } from 'node:path';
import assert from 'node:assert/strict';
const root = fileURLToPath(new URL('../', import.meta.url));
const tasks = JSON.parse(readFileSync(resolve(root,'progress.json'),'utf8'));
const done = new Set(), seen = new Set();
const open = [];
for (const t of tasks) {
  assert(/^S\d\d[A-Z]?(?:-FIX(?:-\d{2})?|-CM)?$/.test(t.id) && !seen.has(t.id), 'Invalid or duplicate ID: '+t.id);
  assert(existsSync(resolve(root,'tasks',t.id+'.md')), 'Missing card '+t.id);
  assert(t.requires.every(x=>seen.has(x)), 'Missing or out-of-order prerequisite '+t.id);
  assert(['todo','active','blocked','done'].includes(t.status), 'Invalid status '+t.id);
  if(t.status!=='todo'){
    assert(t.requires.every(x=>done.has(x)), 'Prerequisite not complete '+t.id);
    assert(readFileSync(resolve(root,'handoffs',t.id+'.md'),'utf8').trim(), 'Missing evidence '+t.id);
  }
  seen.add(t.id);
  if (t.status==='done') done.add(t.id);
  if (['active','blocked'].includes(t.status)) open.push(t);
}
assert(open.length<=1,'Multiple unfinished sessions. Resolve before selecting a task.');
const next = open[0] ?? tasks.find(t=>t.status==='todo' && t.requires.every(x=>done.has(x)));
console.log(done.size+'/'+tasks.length+' completed');
console.log(next ? next.status+' tasks/'+next.id+'.md' : 'All tasks complete. Stop.');
