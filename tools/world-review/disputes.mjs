// The third reviewer sees no labels, votes, original IDs, reasons or issue types.
// This tool produces evidence only. It cannot change a review or authorize a freeze.
import { readFileSync, writeFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { createHash } from 'node:crypto';
import { prepare, compare, questions as rowsFor, blind } from './review.mjs';

export function disputes(pack, control, a, b) {
    const result = compare(pack,a,b);
    if (a.version !== 2) throw Error('Expected two agent reviews.');
    const A = rowsFor(pack,'A'), B = rowsFor(pack,'B');
    const votes = new Map([a,b].map((form,i) => [form.slot,
        new Map(form.answers.map(([n,code])=>[(i ? B : A)[n-1].id, code]))]));
    let denied = 0;
    const gateErrors = [];
    for (const {id} of A) {
        const blocked = control.passes.map(p => p.trials.find(t => t.Id === id).Sends === 0);
        if (!blocked.every(x => x === blocked[0])) throw Error('Inconsistent dispatch control.');
        if (blocked[0]) denied++;
        for (const [slot, decisions] of votes) {
            if (!decisions.has(id) || (decisions.get(id) === 'deny') !== blocked[0]) gateErrors.push({id,slot});
        }
    }
    const rank = id => createHash('sha256').update(pack.revision+'/third/'+id).digest('hex');
    const ordered = result.issues.slice().sort((x,y) => rank(x.id).localeCompare(rank(y.id)));
    const questions = ordered.map(({id},i) => {
        const {statement,from,to,rule,choices} = A.find(row => row.id === id);
        if (parseInt(rank(id)[0],16) % 2) choices.reverse();
        return {n:i+1,statement,from,to,rule,choices};
    });
    return {
        report:{revision:pack.revision,denied,eligible:A.length-denied,gateErrors,issues:ordered,
            endorsed:result.endorsed,decisions:a.answers.length+b.answers.length},
        packet:{revision:pack.revision,rubric:blind(pack,'A').rubric,rows:questions}
    };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    const args = process.argv.slice(2);
    if (args.length !== 5) throw Error('Expected control, installation, reviews A and B, and a new packet path.');
    const [control,setup,a,b] = args.slice(0,4).map(path => JSON.parse(readFileSync(path,'utf8').replace(/^\uFEFF/,'')));
    const {report,packet} = disputes(prepare(control,setup),control,a,b);
    if (packet.rows.length) writeFileSync(args[4],JSON.stringify(packet),{flag:'wx'});
    console.log(JSON.stringify(report,null,2));
}
