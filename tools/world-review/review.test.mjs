import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { disputes } from './disputes.mjs';
import { blind, compare, freeze, prepare, worksheet } from './review.mjs';

// In-memory test data only. No reviewer files or endorsement records are created.
const text = readFileSync(new URL('../../tests/MediaEngine.Api.Tests/WorldQualification/cases.psv',import.meta.url),'utf8');
const cases = text.trim().split(/\r?\n/).slice(1).map(x => x.split('|')).filter(([id]) => !id.startsWith('dev'));
const hash = s => createHash('sha256').update(s).digest('hex').toUpperCase();
const passes = [1,2,3].map(pass => {
    const trials = cases.map(([Id,gate]) => {
        const Sends = Number(['select','empty'].includes(gate));
        return { Id, Sends, Valid:Sends, Stop:false, Reason:Sends ? 'extra' : 'denied', Abstained:0,
            Expected:Number(gate==='select'), Correct:Number(gate==='select'), Proposed:2*Sends };
    });
    trials.sort((x,y) => hash(pass+'/'+x.Id).localeCompare(hash(pass+'/'+y.Id)));
    return {pass, trials, meetsCounts:false};
});
const control = {
    mode:'offline-all-candidates', modelCalls:0, writes:0, charges:0, qualified:false,
    developmentProtocol:'choice-2', version:2, passes,
    manifest:'1A6982C60B711967AB1D7221EC68214E52E14487125BD7C18AEC8181A9724782',
    developmentContract:'6AFDB2A4F7E75E4472752508248AEF148DC5574020B180BF682E8A4E9A6ECAB7',
    contract:'423D3B672525D37EEB1AB21F24428E6D3244FCFCCCA3F5110AE3C3BB8307AB9F'
};
const setup = {
    choiceGitBlob:'943648f54d98538ac2e543a6515ab97f3af6acac', packetGitBlob:'7029c60d3ae95483dc1f903d38eb2bcd81bdb036',
    packetContract:control.contract, choiceContract:control.developmentContract, manifest:control.manifest,
    model:'Qwen_3_4b-Q6_K', adapter:'none', modelSHA256:hash('fixture'), backendSHA256:hash('backend'),
    serverSHA256:hash('server'), loopback:'127.0.0.1:12345 (stopped)', unslothPackage:'fixture', bundledServer:'fixture',
    settings:{max_tokens:2048,temperature:0,cache_prompt:false,deadline_seconds:90,context:8192,slots:1,thinking:false},
    passDigestsSHA256Utf8CommaJoinedCaseIds:passes.map(p=>hash(p.trials.map(t=>t.Id).join(','))),
    optionOrder:'WorldCase.Build with reverse false, subject to independent review', frozen:false,
    scoredCalls:0, reviewerEndorsements:0, transport:'Unsloth LlamaCppBackend._open_stream, single POST, no retry'
};
const pack = prepare(control,setup);
const form = slot => ({ slot, version:1, reviewer:'test-'+slot, revision:pack.revision, endorsed:true,
    answers:cases.map(([id,gate,,,tag]) => [id,gate==='select' ? tag : gate==='empty' ? 'empty' : 'deny']) });

test('worksheets hide labels and reverse both options for each case', () => {
    const rows = slot => JSON.parse(worksheet(pack,slot).match(/const \{slot, revision, rows\} = (.+);/)[1]).rows;
    const a=rows('A'), b=rows('B');
    assert.equal(a.length,120);
    assert.notDeepEqual(a.map(x=>x.id), b.map(x=>x.id));
    for (const x of a) {
        assert.deepEqual(Object.keys(x),['id','statement','from','to','rule','choices']);
        assert.deepEqual(x.choices,b.find(y=>y.id===x.id).choices.reverse());
        assert(!x.id.startsWith('dev'));
    }
});
test('missing, ambiguous, conflicting and jointly incorrect decisions block freeze', () => {
    for (const reason of ['missing','ambiguous','disagree','check-label']) {
        const a=form('A'), b=form('B');
        if (reason==='missing') a.answers.pop();
        else a.answers[0][1] = reason==='ambiguous' ? 'review' : 'empty';
        if (reason==='check-label') b.answers[0][1]='empty';
        assert.equal(compare(pack,a,b).issues[0].reason,reason);
        assert.throws(()=>freeze(pack,a,b));
    }
});
test('reject reuse, stale forms and unendorsed or malformed answers', () => {
    const b=form('B');
    for (const change of [{reviewer:'TEST-a'}, {slot:'A'}, {revision:'old'}, {endorsed:false},
        {answers:[...b.answers,b.answers[0]]}, {answers:[['dev01','empty']]},
        {answers:[['book01','sibling']]}, {answers:[['book01','deny',0]]}]) {
        assert.throws(()=>freeze(pack,form('A'),{...b,...change}));
    }
});
test('control, order, packet and runtime drift fail closed', () => {
    for (const change of [{modelCalls:1}, {manifest:'other'}, {passes:passes.slice(1)}, {contract:'other'}])
        assert.throws(()=>prepare({...control,...change},setup));
    for (const change of [{choiceGitBlob:'other'}, {loopback:'remote'}, {settings:{...setup.settings,thinking:true}}])
        assert.throws(()=>prepare(control,{...setup,...change}));
    const bad=structuredClone(control);
    bad.passes[0].trials.reverse();
    assert.throws(()=>prepare(bad,setup));
    const drift=prepare(control,{...setup,modelSHA256:hash('changed')});
    assert.throws(()=>freeze(drift,form('A'),form('B')));
});
test('a matching pair binds both files without approving installation or inference', () => {
    const record=freeze(pack,form('A'),form('B'));
    assert.equal(record.reviewDigests.length,2);
    assert.equal(record.labelReviewComplete,true);
    assert.equal(record.inferenceAuthorized,false);
    assert.equal(record.installationApproved,false);
    assert.equal(record.qualified,false);
    assert(!JSON.stringify(record).includes('test-A'));
});

const agent = slot => {
    const rows = JSON.parse(worksheet(pack,slot).match(/const \{slot, revision, rows\} = (.+);/)[1]).rows;
    const labels = new Map(form(slot).answers);
    return {slot,kind:'codex',version:2,revision:pack.revision,reviewer:'agent-'+slot,endorsed:true,
        answers:rows.map(({id},i)=>[i+1,labels.get(id),'Fixture explanation for row '+(i+1)])};
};

test('blind packets omit predictable IDs and reverse each option pair', () => {
    const a = blind(pack,'A'), b = blind(pack,'B');
    assert.equal(a.rows.length,120);
    assert.deepEqual(a.rubric,b.rubric);
    assert.notDeepEqual(a.rows.map(x=>x.statement),b.rows.map(x=>x.statement));
    for (const [i,row] of a.rows.entries()) {
        assert.equal(row.n,i+1);
        assert.deepEqual(Object.keys(row),['n','statement','from','to','rule','choices']);
        assert.deepEqual(row.choices,b.rows.find(x=>x.statement===row.statement).choices.reverse());
    }
});

test('agent endorsements and rationales bind without claiming human approval', () => {
    const a=agent('A'), b=agent('B'), record=freeze(pack,a,b);
    assert.equal(record.reviewMethod,'independent-codex');
    assert.equal(freeze(pack,form('A'),form('B')).reviewMethod,'human');
    assert.equal(record.inferenceAuthorized || record.installationApproved || record.qualified,false);
    assert(!JSON.stringify(record).includes('Fixture explanation'));
    a.answers[0][2]='Different explanation for this decision';
    assert.notDeepEqual(record.reviewDigests,freeze(pack,a,b).reviewDigests);
});

test('cannot mix, reuse, omit or mislabel reviews or supply malformed rationales', () => {
    const a=agent('A'), b=agent('B');
    assert.throws(()=>freeze(pack,a,form('B')));
    for (const change of [{kind:'human'},{slot:'A'},{revision:'old'},{reviewer:'AGENT-a'},{endorsed:false},
        {answers:b.answers.slice(1)},{answers:[...b.answers,b.answers[0]]}]) {
        assert.throws(()=>freeze(pack,a,{...b,...change}));
    }
    for (const row of [[1,'deny'],[1,'deny',' '],[1,'deny','x'.repeat(501)],[121,'empty','invalid number'],
        [0,'empty','invalid row'],[1,'bogus','unknown option']]) {
        assert.throws(()=>compare(pack,a,{...b,answers:[row]}));
    }
});

test('disputes stay blind and cannot replace either review or a permission decision', () => {
    const a=agent('A'), b=agent('B');
    const clean = disputes(pack,control,a,b);
    assert.equal(clean.report.denied,24);
    assert.equal(clean.report.eligible,96);
    assert.deepEqual(clean.report.gateErrors,[]);
    assert.deepEqual(clean.packet.rows,[]);
    a.answers.find(x=>x[1]==='deny')[1]='empty';
    b.answers.find(x=>x[1]==='empty')[1]='review';
    const {report,packet}=disputes(pack,control,a,b);
    assert.equal(report.gateErrors.length,1);
    assert.equal(packet.rows.length,2);
    assert.deepEqual(Object.keys(packet.rows[0]),['n','statement','from','to','rule','choices']);
    assert(!JSON.stringify(packet).includes('Fixture explanation'));
    assert.throws(()=>freeze(pack,a,b));
});
