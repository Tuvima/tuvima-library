const social = 'http://127.0.0.1:5198';
const persona = '11111111-1111-4111-8111-111111111111';
const $ = selector => document.querySelector(selector);
const dialog = $('dialog');
const profile = $('#profile');
const add = $('#add');
const play = $('#play');
const collection = $('#collection');
const date = $('input');
const finished = new Set();
let state, current, pending, inbound;

async function post(action, payload = {}) {
    const response = await fetch(action ? '/action' : '/session', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ action, session: state?.session, ...payload }),
        signal: AbortSignal.timeout(5000)
    });
    if (!response.ok) throw new Error('Unavailable');
    return response.json();
}

function message(text = '', failed = false) {
    $('[role=status]').textContent = failed ? '' : text;
    $('[role=alert]').textContent = failed ? text : '';
}

function heading(text) {
    $('h1').textContent = text;
    $('h1').focus();
}

function browse(items, fromWorlds = false) {
    current = null;
    $('article').hidden = true;
    collection.hidden = false;
    collection.replaceChildren();
    heading(fromWorlds ? (items.length > 1 ? 'Choose a Version' : 'Open in Library') : 'Your Library');
    for (const item of items) {
        const card = document.createElement('button');
        const area = document.createElement('span');
        const label = document.createElement('span');
        area.textContent = item.medium === 'book' ? 'Read · 1962' : 'Watch · 2021';
        label.textContent = item.format + (finished.has(item.reference) ? ' · Finished' : '');
        card.className = item.medium;
        card.append(area, 'The Quiet Compass of Vey', label);
        card.onclick = async () => {
            if (profile.disabled) return;
            const session = state.session;
            try {
                const [match] = await post('open', { medium: item.medium, reference: item.reference });
                if (profile.disabled || state.session !== session) return;
                if (!match) throw new Error();
                message();
                current = match;
                collection.hidden = true;
                $('article').hidden = false;
                heading(match.medium === 'book' ? 'Book Details' : 'Movie Details');
                $('#byline').textContent = match.medium === 'book' ? 'A. Morrowfin · 1962' : 'N. Briarvale · 2021';
                $('#format').textContent = match.format;
                $('#progress').hidden = true;
                play.textContent = match.medium === 'book' ? 'Read' : 'Play';
                add.hidden = state.profile !== 'Adult';
                $('#privacy').textContent = add.hidden ? 'This profile stays local.' : 'Disconnected · Your activity stays local.';
            } catch {
                if (!profile.disabled && state.session === session) unavailable();
            }
        };
        collection.append(card);
    }
    if (!items.length) {
        message(state.profile === 'Signed out' ? 'Select a test viewer to continue.' : 'No matching version is available for this viewer.');
        if (fromWorlds) {
            const all = document.createElement('button');
            all.textContent = 'Browse Library';
            all.onclick = () => { message(); browse(state.items); };
            collection.append(all);
        }
    }
}

function stop(text = '', failed = false) {
    const job = pending;
    pending = null;
    if (job) {
        clearInterval(job.timer);
        if (job.nonce && job.phase !== 'approved') {
            job.popup.postMessage({ type: 'worlds.cancel', nonce: job.nonce }, social);
            void post('cancel', { nonce: job.nonce }).catch(() => {});
        }
    }
    add.disabled = false;
    add.textContent = 'Add to Worlds';
    if (state?.profile === 'Adult') $('#privacy').textContent = 'Disconnected · Your activity stays local.';
    message(text, failed);
}

function unavailable() {
    stop('Library is unavailable or the viewer changed. Reload to try again.', true);
    $('article').hidden = true;
    collection.replaceChildren();
}

function load(next) {
    state = next;
    profile.value = next.profile;
    profile.disabled = false;
    finished.clear();
    browse(state.items);
}

profile.onchange = async () => {
    profile.disabled = true;
    inbound = null;
    stop();
    collection.replaceChildren();
    $('article').hidden = true;
    try { load(await post('switch', { profile: profile.value })); }
    catch { unavailable(); }
};
$('#back').onclick = () => { stop(); browse(state.items); };
play.onclick = () => {
    const book = current.medium === 'book';
    if ($('#progress').hidden) {
        $('#progress').hidden = false;
        heading(book ? 'Reader' : 'Player');
        $('#location').textContent = book ? 'Final page' : 'End credits';
        $('#content').textContent = book ? 'At the quay, she set the quiet compass down. North could wait.' : 'The Quiet Compass of Vey · A film by N. Briarvale';
        play.textContent = book ? 'Finish Reading' : 'Finish Watching';
    } else {
        finished.add(current.reference);
        heading(book ? 'Finished Reading' : 'Finished Watching');
        $('#progress').hidden = true;
        play.textContent = book ? 'Read Again' : 'Play Again';
        message('Finished in this preview. No entry was sent.');
    }
};

add.onclick = () => {
    if (pending) return stop('Disconnected. The request was cancelled.');
    const now = new Date();
    date.value = new Date(now.getTime() - now.getTimezoneOffset() * 60000).toISOString().slice(0, 10);
    $('#choice').textContent = current.format;
    dialog.showModal();
};
$('#cancel').onclick = () => dialog.close();
$('form').onsubmit = event => {
    event.preventDefault();
    dialog.close();
    const popup = window.open(social + '/worlds.html', '_blank');
    if (!popup) return message('Allow this window to review your entry in Worlds.', true);
    const job = pending = { popup, phase: 'starting', started: performance.now(), date: date.value, item: current };
    add.textContent = 'Disconnect';
    $('#privacy').textContent = 'Waiting for Worlds · One entry only';
    message('Continue in the Worlds window to review and save.');
    job.timer = setInterval(() => {
        if (popup.closed || performance.now() - job.started >= 120000)
            stop('Disconnected. Check your diary before trying again.', true);
    }, 500);
};

window.addEventListener('pagehide', () => stop());
window.addEventListener('message', async ({ origin, source, data }) => {
    if (origin !== social || !source || !data) return;
    if (source === inbound && data.type === 'worlds.open') {
        inbound = null;
        window.opener = null;
        const session = state.session;
        try {
            const { medium, reference } = data;
            if (!['book', 'film'].includes(medium) || typeof reference !== 'string' || reference.length > 80)
                throw new Error();
            const items = await post('open', { medium, reference });
            if (!profile.disabled && state.session === session) browse(items, true);
        } catch {
            if (!profile.disabled && state.session === session) browse([], true);
        }
        return;
    }
    const job = pending;
    if (!job || source !== job.popup) return;
    if (performance.now() - job.started >= 120000) return stop('Request expired.', true);
    try {
        if (data.type === 'worlds.ready' && job.phase === 'starting') {
            if (data.personaId !== persona) return stop('The global persona does not match this viewer.', true);
            job.phase = 'looking';
            const { medium, reference } = job.item;
            const offer = await post('begin', { medium, reference, personaId: persona, date: job.date });
            if (job !== pending) return void post('cancel', { nonce: offer.nonce }).catch(() => {});
            job.nonce = offer.nonce;
            job.phase = 'offered';
            source.postMessage({ type: 'worlds.offer', ...offer }, social);
        } else if (job.nonce && data.nonce === job.nonce) {
            if (data.type === 'worlds.cancel') return stop('Request cancelled.');
            if (data.type === 'worlds.saved' && job.phase === 'approved')
                return stop('Saved privately. View your entry in the Worlds window.');
            if (data.type !== 'worlds.confirm' || job.phase !== 'offered') return;
            if (data.personaId !== persona) return stop('The global persona changed.', true);
            job.phase = 'checking';
            const { ticket, nonce } = data;
            const { proof } = await post('approve', { nonce, personaId: persona, ticket });
            if (job !== pending) return;
            if (performance.now() - job.started >= 120000) return stop('Request expired.', true);
            job.phase = 'approved';
            add.disabled = true;
            add.textContent = 'Saving…';
            source.postMessage({ type: 'worlds.approved', nonce, ticket, proof }, social);
        }
    } catch { if (job === pending) stop('Unable to confirm. Check the viewer and try again.', true); }
});

try {
    load(await post());
    if (location.pathname === '/worlds/open' && window.opener) {
        inbound = window.opener;
        collection.replaceChildren();
        heading('Open in Library');
        inbound.postMessage({ type: 'library.ready' }, social);
    }
} catch { unavailable(); }
